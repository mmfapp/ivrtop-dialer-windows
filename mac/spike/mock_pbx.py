#!/usr/bin/env python3
"""
mock_pbx.py - a tiny UDP SIP registrar + presence notifier for testing the baresip engine without a real PBX.
Spike/test tool only. Never point it at, or use it instead of, a production system.

  python mock_pbx.py <listen_ip> [port] [--auth-fail] [--auth-fail-after S] [--auth-ok-after S2] [--sub-expires N] [--invite] [--refer CODE]
                     [--seconds N]

Default mode: REGISTER -> 200 OK. SUBSCRIBE (Event: presence) -> 200 OK, then NOTIFYs with Asterisk-style PIDF:
Ready, On the phone, Ringing, On hold, Unavailable (one per second).
--auth-fail: every REGISTER/SUBSCRIBE gets 401 (as with a wrong password). The log shows how many requests arrive,
so you can check the engine's Fail2Ban behaviour: one challenged pair, then silence.
--auth-fail-after S: as --auth-fail, but only S seconds after the start (a password changed on the PBX while the engine
is registered and subscribed). The totals then also list what arrived after that point ("late").
--auth-ok-after S2: with --auth-fail-after, accept credentials again from S2 seconds (the user put in the new password).
"late" then counts only requests between S and S2, and "recovered" lists what arrived after S2.
--sub-expires N: answer SUBSCRIBEs with Expires: N, so the engine refreshes them after 0.9 * N seconds.
SUBSCRIBE (Event: message-summary) -> 200 OK, then two MWI NOTIFYs: "Voice-Message: 2/5 (1/0)", then "0/7 (0/0)".
--invite: 1 s after the first successful REGISTER, send one INVITE to the registered Contact, the way Asterisk does,
with P-Asserted-Identity, Alert-Info and X-Asterisk-Linkedid. Final responses are ACKed and logged ("INVITE -> 603"); a 3xx also logs its Contact.
--refer CODE: with --invite, an in-dialog REFER (blind transfer) from the engine gets 202 Accepted, then one NOTIFY whose
sipfrag is "SIP/2.0 CODE ..." (200: the transfer worked; 486: it failed), as Asterisk reports a blind transfer.
An INVITE from the engine (a new call) is answered at once with 200 OK (PCMU). A REFER whose Refer-To has Replaces
(attended transfer) is checked against those calls ("Replaces dialog matches an answered call"); with --refer 200 the
replaced call is then ended with BYE, as Asterisk does.
--unsolicited-mwi: 1.5 s after the first successful REGISTER, an out-of-dialog MWI NOTIFY (no SUBSCRIBE, no To tag, no
Subscription-State, as Asterisk with "mailboxes" on the endpoint) to the registered Contact ("Voice-Message: 3/4"), and
one to a user that is not registered ("9/9"). The responses are logged ("unsolicited MWI to contact -> 200").
--send-refer TARGET: with --invite, 2 s after the engine answered, send it an in-dialog REFER (the PBX transfers the
engine's user, as Asterisk's Transfer()) with Refer-To: <TARGET>. The 202, the engine's NOTIFYs ("sipfrag: SIP/2.0 100
Trying") are logged; after a 2xx sipfrag the first call is ended with BYE, as the transferor does. An INVITE from the
engine to user 486 is answered 486 Busy Here (a transfer target that fails). In-dialog re-INVITEs (hold) get 200 with SDP.
"""
import socket
import sys
import time
import uuid

PIDF = {
    "Ready": ("open", ""),
    "On the phone": ("open", "<rpid:activities><rpid:on-the-phone/></rpid:activities>"),
    "Ringing": ("open", ""),
    "On hold": ("open", "<rpid:activities><rpid:on-the-phone/></rpid:activities>"),
    "Unavailable": ("closed", ""),
}


def pidf(entity, note):
    basic, activity = PIDF[note]
    return (
        '<?xml version="1.0" encoding="UTF-8"?>\r\n'
        '<presence entity="%s" xmlns="urn:ietf:params:xml:ns:pidf" '
        'xmlns:dm="urn:ietf:params:xml:ns:pidf:data-model" xmlns:rpid="urn:ietf:params:xml:ns:pidf:rpid">\r\n'
        "<note>%s</note>\r\n"
        '<tuple id="mock"><status><basic>%s</basic></status></tuple>\r\n'
        '<dm:person id="p1">%s</dm:person>\r\n'
        "</presence>\r\n" % (entity, note, basic, activity)
    )


def parse(data):
    head, _, body = data.partition("\r\n\r\n")
    lines = head.split("\r\n")
    start = lines[0]
    hdrs = []
    for line in lines[1:]:
        if ":" in line:
            k, v = line.split(":", 1)
            hdrs.append((k.strip(), v.strip()))
    return start, hdrs, body


def get(hdrs, name, default=None):
    for k, v in hdrs:
        if k.lower() == name.lower():
            return v
    return default


def get_all(hdrs, name):
    return [v for k, v in hdrs if k.lower() == name.lower()]


def reply(sock, addr, hdrs, code, reason, extra="", totag=None, body=""):
    to = get(hdrs, "To")
    if totag and ";tag=" not in to:
        to += ";tag=" + totag
    msg = "SIP/2.0 %d %s\r\n" % (code, reason)
    for v in get_all(hdrs, "Via"):
        msg += "Via: %s\r\n" % v
    msg += "From: %s\r\nTo: %s\r\nCall-ID: %s\r\nCSeq: %s\r\n" % (get(hdrs, "From"), to, get(hdrs, "Call-ID"), get(hdrs, "CSeq"))
    msg += extra + "Content-Length: %d\r\n\r\n%s" % (len(body.encode()), body)
    sock.sendto(msg.encode(), addr)
    return to


def uri_of(nameaddr):
    """<sip:x@h;p>;tag=1 -> sip:x@h;p"""
    return nameaddr.split("<")[-1].split(">")[0] if "<" in nameaddr else nameaddr.split(";")[0]


def main():
    ip = sys.argv[1]
    port = int(sys.argv[2]) if len(sys.argv) > 2 and sys.argv[2].isdigit() else 5070
    auth_fail = "--auth-fail" in sys.argv
    fail_after = float(sys.argv[sys.argv.index("--auth-fail-after") + 1]) if "--auth-fail-after" in sys.argv else None
    sub_expires = sys.argv[sys.argv.index("--sub-expires") + 1] if "--sub-expires" in sys.argv else None
    dialogs = set()    # Call-IDs of subscriptions seen (NOTIFYs only for a new one, not for refreshes)
    late = {}          # requests after --auth-fail-after (and before --auth-ok-after)
    ok_after = float(sys.argv[sys.argv.index("--auth-ok-after") + 1]) if "--auth-ok-after" in sys.argv else None
    recovered = {}     # requests after --auth-ok-after
    send_invite = "--invite" in sys.argv
    unsolicited = "--unsolicited-mwi" in sys.argv
    unsol_at = None    # (due_time, addr, Contact URI, To) of the unsolicited MWI NOTIFYs
    unsol_ids = {}     # Call-ID -> label, to log their responses
    invite_at = None   # (due_time, addr, Contact URI, To) of the test INVITE
    invite = None      # the test INVITE once sent: branch, Call-ID, From, To, target
    refer_code = int(sys.argv[sys.argv.index("--refer") + 1]) if "--refer" in sys.argv else 200
    refer_notify = []  # (due_time, addr, NOTIFY text, code) for a REFER; code 0 = the BYE of a replaced call
    answered = {}      # Call-ID -> To (with our tag), From, Contact, addr of calls from the engine that we answered
    send_refer = sys.argv[sys.argv.index("--send-refer") + 1] if "--send-refer" in sys.argv else None
    refer_at = None    # (due_time, addr, engine Contact, engine To) of the REFER we send
    refer_dlg = None   # the answered test INVITE's dialog once the REFER is sent
    seconds = int(sys.argv[sys.argv.index("--seconds") + 1]) if "--seconds" in sys.argv else 30
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.bind((ip, port))
    sock.settimeout(0.2)
    t0 = time.time()
    counts = {}
    notify_queue = []  # (due_time, addr, dialog, note)
    print("mock_pbx on %s:%d auth_fail=%s for %ds" % (ip, port, auth_fail, seconds), flush=True)

    while time.time() - t0 < seconds:
        now = time.time()
        while notify_queue and notify_queue[0][0] <= now:
            _, addr, dlg, event, ctype, body, label = notify_queue.pop(0)
            dlg["cseq"] += 1
            msg = (
                "NOTIFY %s SIP/2.0\r\nVia: SIP/2.0/UDP %s:%d;branch=z9hG4bK%s\r\nMax-Forwards: 70\r\n"
                "From: %s\r\nTo: %s\r\nCall-ID: %s\r\nCSeq: %d NOTIFY\r\nContact: <sip:mock@%s:%d>\r\n"
                "Event: %s\r\nSubscription-State: active;expires=%s\r\n"
                "Content-Type: %s\r\nContent-Length: %d\r\n\r\n%s"
                % (dlg["contact"], ip, port, uuid.uuid4().hex[:12], dlg["from"], dlg["to"], dlg["callid"],
                   dlg["cseq"], ip, port, event, dlg["expires"], ctype, len(body.encode()), body)
            )
            sock.sendto(msg.encode(), addr)
            print("%6.1fs -> NOTIFY %s" % (now - t0, label), flush=True)
        while refer_notify and refer_notify[0][0] <= now:
            _, naddr, msg, code = refer_notify.pop(0)
            sock.sendto(msg.encode(), naddr)
            if code:
                print("%6.1fs -> NOTIFY sipfrag %d" % (now - t0, code), flush=True)
            else:
                print("%6.1fs -> BYE to the replaced call" % (now - t0), flush=True)
        if unsol_at and unsol_at[0] <= now:
            _, uaddr, target, to = unsol_at
            unsol_at = None
            host = target.split("@", 1)[1] if "@" in target else target[4:]
            for label, ruri, vm in [("to contact", target, "3/4 (0/0)"), ("to unknown user", "sip:nobody@" + host, "9/9 (0/0)")]:
                callid = uuid.uuid4().hex + "@mock"
                unsol_ids[callid] = label
                body = "Messages-Waiting: yes\r\nMessage-Account: sip:*97@%s\r\nVoice-Message: %s\r\n" % (ip, vm)
                msg = ("NOTIFY %s SIP/2.0\r\nVia: SIP/2.0/UDP %s:%d;branch=z9hG4bK%s\r\nMax-Forwards: 70\r\n"
                       "From: <sip:asterisk@%s>;tag=mwi%s\r\nTo: <%s>\r\nCall-ID: %s\r\nCSeq: 1 NOTIFY\r\n"
                       "Contact: <sip:mock@%s:%d>\r\nEvent: message-summary\r\n"
                       "Content-Type: application/simple-message-summary\r\nContent-Length: %d\r\n\r\n%s"
                       % (ruri, ip, port, uuid.uuid4().hex[:12], ip, uuid.uuid4().hex[:6], ruri, callid, ip, port,
                          len(body.encode()), body))
                sock.sendto(msg.encode(), uaddr)
                print("%6.1fs -> unsolicited MWI %s %s" % (now - t0, label, vm), flush=True)
        if refer_at and refer_at[0] <= now:
            _, raddr, rcontact, rto = refer_at
            refer_at = None
            refer_dlg = {"addr": raddr, "contact": rcontact, "to": rto}
            msg = ("REFER %s SIP/2.0\r\nVia: SIP/2.0/UDP %s:%d;branch=z9hG4bK%s\r\nMax-Forwards: 70\r\n"
                   "From: %s\r\nTo: %s\r\nCall-ID: %s\r\nCSeq: 2 REFER\r\nContact: <sip:mock@%s:%d>\r\n"
                   "Refer-To: <%s>\r\nReferred-By: <sip:asterisk@%s>\r\nContent-Length: 0\r\n\r\n"
                   % (rcontact, ip, port, uuid.uuid4().hex[:12], invite["from"], rto, invite["callid"], ip, port,
                      send_refer, ip))
            sock.sendto(msg.encode(), raddr)
            print("%6.1fs -> REFER Refer-To: <%s>" % (now - t0, send_refer), flush=True)
        if invite_at and invite_at[0] <= now:
            _, iaddr, target, to = invite_at
            invite_at = None
            invite = {"branch": "z9hG4bK" + uuid.uuid4().hex[:12], "callid": uuid.uuid4().hex + "@mock",
                      "from": '"From Name" <sip:0509999999@%s>;tag=inv%s' % (ip, uuid.uuid4().hex[:6]), "to": to,
                      "target": target}
            sdp = ("v=0\r\no=- 1 1 IN IP4 %s\r\ns=-\r\nc=IN IP4 %s\r\nt=0 0\r\nm=audio 40000 RTP/AVP 0 101\r\n"
                   "a=rtpmap:0 PCMU/8000\r\na=rtpmap:101 telephone-event/8000\r\na=sendrecv\r\n" % (ip, ip))
            msg = (
                "INVITE %s SIP/2.0\r\nVia: SIP/2.0/UDP %s:%d;branch=%s\r\nMax-Forwards: 70\r\n"
                "From: %s\r\nTo: %s\r\nCall-ID: %s\r\nCSeq: 1 INVITE\r\nContact: <sip:mock@%s:%d>\r\n"
                'P-Asserted-Identity: "Reception" <sip:035551234@%s>\r\n'
                "Alert-Info: <http://example.invalid/ring>;info=alert-internal\r\n"
                "X-Asterisk-Linkedid: 1700000000.42\r\n"
                "Content-Type: application/sdp\r\nContent-Length: %d\r\n\r\n%s"
                % (target, ip, port, invite["branch"], invite["from"], to, invite["callid"], ip, port, ip,
                   len(sdp.encode()), sdp)
            )
            sock.sendto(msg.encode(), iaddr)
            print("%6.1fs -> INVITE %s" % (now - t0, target), flush=True)
        try:
            data, addr = sock.recvfrom(65535)
        except socket.timeout:
            continue
        except ConnectionResetError:
            # Windows: an ICMP port unreachable for an earlier send (the engine under test has quit) surfaces here
            continue
        start, hdrs, body = parse(data.decode(errors="replace"))
        if start.startswith("SIP/2.0"):
            # responses to our NOTIFYs, or to the test INVITE
            if get(hdrs, "Call-ID") in unsol_ids:
                print("%6.1fs <- unsolicited MWI %s -> %s" % (time.time() - t0, unsol_ids[get(hdrs, "Call-ID")],
                                                             start.split(" ")[1]), flush=True)
                continue
            if invite and get(hdrs, "Call-ID") == invite["callid"] and "REFER" in (get(hdrs, "CSeq") or ""):
                print("%6.1fs <- REFER -> %s" % (time.time() - t0, start.split(" ")[1]), flush=True)
                continue
            if invite and get(hdrs, "Call-ID") == invite["callid"] and "BYE" in (get(hdrs, "CSeq") or ""):
                print("%6.1fs <- BYE -> %s" % (time.time() - t0, start.split(" ")[1]), flush=True)
                continue
            if invite and get(hdrs, "Call-ID") == invite["callid"] and "INVITE" in (get(hdrs, "CSeq") or ""):
                code = int(start.split(" ")[1])
                print("%6.1fs <- INVITE -> %d" % (time.time() - t0, code), flush=True)
                if 300 <= code < 400:   # a redirect: the engine names the target in Contact
                    print("%6.1fs    redirect Contact: %s" % (time.time() - t0, get(hdrs, "Contact", "")), flush=True)
                if code >= 300:   # ACK for a final non-2xx response: same branch, To with the response's tag
                    ack = ("ACK %s SIP/2.0\r\nVia: SIP/2.0/UDP %s:%d;branch=%s\r\nMax-Forwards: 70\r\n"
                           "From: %s\r\nTo: %s\r\nCall-ID: %s\r\nCSeq: 1 ACK\r\nContent-Length: 0\r\n\r\n"
                           % (invite["target"], ip, port, invite["branch"], invite["from"], get(hdrs, "To"),
                              invite["callid"]))
                    sock.sendto(ack.encode(), addr)
                elif code >= 200:  # ACK for a 2xx: a new transaction to the answerer's Contact
                    contact = get(hdrs, "Contact", "")
                    contact = contact.split("<")[-1].split(">")[0] if "<" in contact else contact.split(";")[0]
                    ack = ("ACK %s SIP/2.0\r\nVia: SIP/2.0/UDP %s:%d;branch=z9hG4bK%s\r\nMax-Forwards: 70\r\n"
                           "From: %s\r\nTo: %s\r\nCall-ID: %s\r\nCSeq: 1 ACK\r\nContent-Length: 0\r\n\r\n"
                           % (contact or invite["target"], ip, port, uuid.uuid4().hex[:12], invite["from"],
                              get(hdrs, "To"), invite["callid"]))
                    sock.sendto(ack.encode(), addr)
                    if send_refer and refer_at is None and refer_dlg is None:
                        refer_at = (time.time() + 2.0, addr, contact or invite["target"], get(hdrs, "To"))
            continue
        method = start.split(" ", 1)[0]
        authed = get(hdrs, "Authorization") is not None or get(hdrs, "Proxy-Authorization") is not None
        counts[method] = counts.get(method, 0) + 1
        print("%6.1fs <- %s #%d%s expires=%s" % (time.time() - t0, method, counts[method], " (with auth)" if authed else "",
                                             get(hdrs, "Expires", "-")), flush=True)
        if method == "NOTIFY" and (get(hdrs, "Event") or "").lower().startswith("refer"):
            frag = body.strip().split("\r\n")[0] if body.strip() else "-"
            print("%6.1fs    sipfrag: %s (%s)" % (time.time() - t0, frag, get(hdrs, "Subscription-State", "-")), flush=True)
            reply(sock, addr, hdrs, 200, "OK")
            parts = frag.split(" ")
            if refer_dlg and len(parts) > 1 and parts[1].isdigit() and 200 <= int(parts[1]) < 300:
                # the transfer worked: the transferor ends the first call
                bye = ("BYE %s SIP/2.0\r\nVia: SIP/2.0/UDP %s:%d;branch=z9hG4bK%s\r\nMax-Forwards: 70\r\n"
                       "From: %s\r\nTo: %s\r\nCall-ID: %s\r\nCSeq: 3 BYE\r\nContent-Length: 0\r\n\r\n"
                       % (refer_dlg["contact"], ip, port, uuid.uuid4().hex[:12], invite["from"], refer_dlg["to"],
                          invite["callid"]))
                sock.sendto(bye.encode(), refer_dlg["addr"])
                print("%6.1fs -> BYE to the transferred call" % (time.time() - t0), flush=True)
                refer_dlg = None
            continue
        if method == "INFO":   # DTMF as SIP INFO: Content-Type and body on one line ("Signal=5 Duration=250")
            print("%6.1fs    INFO %s %s" % (time.time() - t0, get(hdrs, "Content-Type", "-"), " ".join(body.split())), flush=True)

        now_s = time.time() - t0
        healed = ok_after is not None and now_s >= ok_after
        failing = auth_fail or (fail_after is not None and now_s >= fail_after and not healed)
        if fail_after is not None and now_s >= fail_after:
            key = method + (" with auth" if authed else "") + (" expires=0" if get(hdrs, "Expires") == "0" else "")
            if healed:
                key = method + (" event=" + get(hdrs, "Event", "-").split(";")[0].strip() if method == "SUBSCRIBE" else "") \
                      + (" expires=0" if get(hdrs, "Expires") == "0" else "")
                recovered[key] = recovered.get(key, 0) + 1
            else:
                late[key] = late.get(key, 0) + 1
        if failing and method in ("REGISTER", "SUBSCRIBE"):
            reply(sock, addr, hdrs, 401, "Unauthorized",
                  'WWW-Authenticate: Digest realm="mock", nonce="%s", algorithm=MD5, qop="auth"\r\n' % uuid.uuid4().hex)
            continue

        if method == "REGISTER":
            contact = get(hdrs, "Contact", "")
            exp = get(hdrs, "Expires", "300")
            reply(sock, addr, hdrs, 200, "OK", "Contact: %s;expires=%s\r\nExpires: %s\r\n" % (contact, exp, exp), totag="reg1")
            if unsolicited and not unsol_ids and unsol_at is None and exp != "0":
                unsol_at = (time.time() + 1.5, addr, uri_of(contact), get(hdrs, "To"))
            if send_invite and invite is None and invite_at is None and exp != "0":
                target = contact.split("<")[-1].split(">")[0] if "<" in contact else contact.split(";")[0]
                invite_at = (time.time() + 1.0, addr, target, get(hdrs, "To"))
        elif method == "SUBSCRIBE":
            exp = get(hdrs, "Expires", "600")
            if sub_expires and exp != "0":
                exp = sub_expires
            event = (get(hdrs, "Event") or "").split(";")[0].strip().lower()
            totag = "sub" + uuid.uuid4().hex[:6]
            to = get(hdrs, "To")
            if ";tag=" in to:   # a refresh in the dialog: keep its tag
                totag = to.split(";tag=")[1].split(";")[0]
            reply(sock, addr, hdrs, 200, "OK", "Expires: %s\r\nContact: <sip:mock@%s:%d>\r\n" % (exp, ip, port), totag=totag)
            callid = get(hdrs, "Call-ID")
            if exp != "0" and callid not in dialogs:
                dialogs.add(callid)
                contact = get(hdrs, "Contact", "").strip("<>").split(">")[0]
                entity = to.split("<")[-1].split(">")[0] if "<" in to else to.split(";")[0]
                dlg = {"contact": contact, "from": to + ";tag=" + totag, "to": get(hdrs, "From"),
                       "callid": callid, "cseq": 0, "entity": entity, "expires": exp}
                base = time.time() + 0.5
                if event == "message-summary":
                    for i, (wait, vm) in enumerate([("yes", "2/5 (1/0)"), ("no", "0/7 (0/0)")]):
                        body = ("Messages-Waiting: %s\r\nMessage-Account: sip:*97@%s\r\nVoice-Message: %s\r\n"
                                % (wait, ip, vm))
                        notify_queue.append((base + i, addr, dlg, "message-summary",
                                             "application/simple-message-summary", body, "MWI " + vm))
                else:
                    for i, note in enumerate(["Ready", "On the phone", "Ringing", "On hold", "Unavailable"]):
                        notify_queue.append((base + i, addr, dlg, "presence", "application/pidf+xml",
                                             pidf(dlg["entity"], note), note))
                notify_queue.sort(key=lambda n: n[0])
        elif method == "INVITE" and ";tag=" not in (get(hdrs, "To") or "") and start.split(" ")[1].startswith("sip:486@"):
            # a transfer target that is busy
            reply(sock, addr, hdrs, 486, "Busy Here", totag="busy" + uuid.uuid4().hex[:6])
            print("%6.1fs -> 486 to INVITE %s" % (time.time() - t0, start.split(" ")[1]), flush=True)
        elif method == "INVITE" and ";tag=" in (get(hdrs, "To") or ""):
            # a re-INVITE in a dialog (hold / resume): answer the offer, recvonly when it holds
            hold = "a=sendonly" in body or "a=inactive" in body
            sdp = ("v=0\r\no=- 3 3 IN IP4 %s\r\ns=-\r\nc=IN IP4 %s\r\nt=0 0\r\nm=audio 40000 RTP/AVP 0 101\r\n"
                   "a=rtpmap:0 PCMU/8000\r\na=rtpmap:101 telephone-event/8000\r\na=%s\r\n"
                   % (ip, ip, "recvonly" if hold else "sendrecv"))
            reply(sock, addr, hdrs, 200, "OK", "Contact: <sip:mock@%s:%d>\r\nContent-Type: application/sdp\r\n" % (ip, port),
                  body=sdp)
            print("%6.1fs -> 200 OK to re-INVITE (%s)" % (time.time() - t0, "hold" if hold else "resume"), flush=True)
        elif method == "INVITE" and ";tag=" not in (get(hdrs, "To") or ""):
            # A call from the engine (e.g. the consultation call of an attended transfer): answered at once with PCMU.
            callid = get(hdrs, "Call-ID")
            sdp = ("v=0\r\no=- 2 2 IN IP4 %s\r\ns=-\r\nc=IN IP4 %s\r\nt=0 0\r\nm=audio 40002 RTP/AVP 0 101\r\n"
                   "a=rtpmap:0 PCMU/8000\r\na=rtpmap:101 telephone-event/8000\r\na=sendrecv\r\n" % (ip, ip))
            prev = answered.get(callid)   # a retransmitted INVITE gets the same To tag
            totag = prev["to"].split(";tag=")[1] if prev else "ans" + uuid.uuid4().hex[:6]
            to = reply(sock, addr, hdrs, 200, "OK", "Contact: <sip:mock@%s:%d>\r\nContent-Type: application/sdp\r\n" % (ip, port),
                       totag=totag, body=sdp)
            answered[callid] = {"to": to, "from": get(hdrs, "From"), "contact": uri_of(get(hdrs, "Contact", "")), "addr": addr}
            print("%6.1fs -> 200 OK to INVITE %s (Call-ID %s)" % (time.time() - t0, start.split(" ")[1], callid), flush=True)
            if not prev:
                # headers the app added (caller ID choice, X- headers); test [23] checks them
                for k, v in hdrs:
                    if k.lower() in ("p-preferred-identity", "p-asserted-identity", "via-evil") or k.lower().startswith("x-"):
                        print("    INVITE header %s: %s" % (k, v), flush=True)
        elif method == "ACK":
            pass   # never answered
        elif method == "REFER":
            # In the call's dialog: From / To swap for our NOTIFY; the REFER's CSeq number is the subscription id.
            refer_to = get(hdrs, "Refer-To", "")
            print("%6.1fs    Refer-To: %s" % (time.time() - t0, refer_to), flush=True)
            # Attended transfer: Refer-To <target?Replaces=callid%3Bto-tag%3D..%3Bfrom-tag%3D..>. Like Asterisk, after
            # a successful transfer the replaced call (one we answered) is ended with BYE.
            if "Replaces=" in refer_to and refer_code < 300:
                rep = refer_to.split("Replaces=", 1)[1].split(">")[0].replace("%3B", ";").replace("%3b", ";").replace("%3D", "=").replace("%3d", "=")
                rcid = rep.split(";")[0]
                params = dict(p.split("=", 1) for p in rep.split(";")[1:] if "=" in p)
                d = answered.get(rcid)
                ok = d is not None and params.get("to-tag") == d["to"].split(";tag=")[1].split(";")[0] \
                    and params.get("from-tag") == (d["from"].split(";tag=")[1].split(";")[0] if ";tag=" in d["from"] else None)
                print("%6.1fs    Replaces dialog %s" % (time.time() - t0, "matches an answered call" if ok else "UNKNOWN " + rep), flush=True)
                if ok:
                    bye = ("BYE %s SIP/2.0\r\nVia: SIP/2.0/UDP %s:%d;branch=z9hG4bK%s\r\nMax-Forwards: 70\r\n"
                           "From: %s\r\nTo: %s\r\nCall-ID: %s\r\nCSeq: 2 BYE\r\nContent-Length: 0\r\n\r\n"
                           % (d["contact"], ip, port, uuid.uuid4().hex[:12], d["to"], d["from"], rcid))
                    refer_notify.append((time.time() + 0.8, d["addr"], bye, 0))
            reply(sock, addr, hdrs, 202, "Accepted", "Contact: <sip:mock@%s:%d>\r\n" % (ip, port))
            contact = get(hdrs, "Contact", "")
            contact = contact.split("<")[-1].split(">")[0] if "<" in contact else contact.split(";")[0]
            frag = "SIP/2.0 %d %s\r\n" % (refer_code, "OK" if refer_code < 300 else "Busy Here")
            msg = (
                "NOTIFY %s SIP/2.0\r\nVia: SIP/2.0/UDP %s:%d;branch=z9hG4bK%s\r\nMax-Forwards: 70\r\n"
                "From: %s\r\nTo: %s\r\nCall-ID: %s\r\nCSeq: 2 NOTIFY\r\nContact: <sip:mock@%s:%d>\r\n"
                "Event: refer;id=%s\r\nSubscription-State: terminated;reason=noresource\r\n"
                "Content-Type: message/sipfrag;version=2.0\r\nContent-Length: %d\r\n\r\n%s"
                % (contact, ip, port, uuid.uuid4().hex[:12], get(hdrs, "To"), get(hdrs, "From"), get(hdrs, "Call-ID"),
                   ip, port, (get(hdrs, "CSeq") or "1").split(" ")[0], len(frag.encode()), frag)
            )
            refer_notify.append((time.time() + 0.3, addr, msg, refer_code))
            refer_notify.sort(key=lambda n: n[0])
        else:
            reply(sock, addr, hdrs, 200, "OK")

    print("totals: %s" % counts, flush=True)
    if fail_after is not None:
        print("late: %s" % dict(sorted(late.items())), flush=True)
        if ok_after is not None:
            print("recovered: %s" % dict(sorted(recovered.items())), flush=True)


if __name__ == "__main__":
    main()
