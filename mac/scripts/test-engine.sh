#!/usr/bin/env bash
# test-engine.sh - automated engine tests on macOS, without a real PBX.
#
#   mac/scripts/test-engine.sh [path/to/ivr_spike]
#
# Two engine instances call each other on the machine's LAN address (baresip ignores 127.0.0.1), with
# IVR_TEST_AUDIO=1 (440 Hz tone instead of the microphone, received audio to a WAV file: no audio devices needed).
# BLF, MWI, transfer and the Fail2Ban stops run against mac/spike/mock_pbx.py. Logs: mac/build/test-logs. Exit code 1 if any check fails.
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SPIKE="${1:-$ROOT/mac/build/spike-out/ivr_spike}"
LOGS="$ROOT/mac/build/test-logs"
MOCK="$ROOT/mac/spike/mock_pbx.py"
FAIL=0
PASS=0
PY="${PYTHON:-python3}"              # Windows runners: PYTHON=python
NO_AUDIO="${IVR_NO_TEST_AUDIO:-0}"   # 1: the engine under test has no IVR_TEST_AUDIO files (Windows pjsua null-audio build)

[ -x "$SPIKE" ] || { echo "ivr_spike not found: $SPIKE (run mac/scripts/build-engine.sh first)"; exit 1; }
SPIKE="$(cd "$(dirname "$SPIKE")" && pwd)/$(basename "$SPIKE")"   # the tests run it from their log folders

IP="${TEST_IP:-$(ipconfig getifaddr en0 2>/dev/null || ipconfig getifaddr en1 2>/dev/null || true)}"
if [ -z "$IP" ]; then
  IP="$(ifconfig | awk '/inet / && $2 != "127.0.0.1" {print $2; exit}')"
fi
[ -n "$IP" ] || { echo "no LAN IPv4 address found"; exit 1; }
echo "engine tests on $IP with $SPIKE"

rm -rf "$LOGS"; mkdir -p "$LOGS/alice" "$LOGS/bob"
export IVR_TEST_AUDIO=1

# run with a time limit (macOS has no GNU timeout)
limit() { local s="$1"; shift; perl -e 'alarm shift; exec @ARGV' "$s" "$@"; }

check() { # description, command...
  if "${@:2}"; then echo "  PASS  $1"; PASS=$((PASS + 1)); else echo "  FAIL  $1"; FAIL=$((FAIL + 1)); fi
}
has() { grep -aq -- "$2" "$1"; }
# The mock PBX is ready once it prints its first line (after bind). Python can take seconds to start on a busy CI
# runner (windows-ci run 50232844164: about 4 s, the first REGISTER was lost and test [4] ran out of time).
mock_ready() { local i; for i in $(seq 1 100); do grep -aq '^mock_pbx on' "$1" 2>/dev/null && return 0; sleep 0.1; done; echo "  (mock PBX not ready after 10 s: $1)"; }

# call <name> <bob script> <alice script>: bob answers on 5092, alice calls from 5091
call() {
  local name="$1"
  ( cd "$LOGS/bob" && printf "x\n$2" | limit 40 "$SPIKE" bob "$IP" udp srtp 5092 > "$LOGS/$name.bob.log" 2>&1 ) &
  local bob=$!
  sleep 1
  ( cd "$LOGS/alice" && printf "x\nw 800\nc sip:bob@$IP:5092\n$3" | limit 40 "$SPIKE" alice "$IP" udp srtp 5091 > "$LOGS/$name.alice.log" 2>&1 )
  wait "$bob" 2>/dev/null
  sleep 1
}

# 4 RFC 4733 digits take about 1 s to send; the hold is asked for right after them: the engine sends it when the
# digits are out (before, the re-INVITE cut off the queued ones).
echo "[1] answered call: Opus + SRTP, DTMF, hold at once after the digits, alice hangs up"
call answered 'w 4000\na\nw 11000\nq\n' 'w 6000\nd 159#\no\nw 4000\no\nw 1500\ns\nh\nw 1000\nq\n'
A="$LOGS/answered.alice.log"; Bo="$LOGS/answered.bob.log"
check "bob got the incoming call"            has "$Bo" "\[incoming\]"
check "alice CONFIRMED"                     has "$A"  "CONFIRMED"
check "codec opus, SRTP active"             has "$A"  "codec=opus/48000.*srtp=1"
check "RTP sent (tx_bytes > 0)"             grep -aqE "tx_bytes=[1-9]" "$A"
check "DTMF 1 5 9 # received"               bash -c "grep -aq \"'1'\" '$Bo' && grep -aq \"'5'\" '$Bo' && grep -aq \"'9'\" '$Bo' && grep -aq \"'#'\" '$Bo'"
check "hold seen by peer"                   has "$Bo" "remote_hold=1"
check "alice end code 200"                  has "$A"  "DISCONNECTED last=200"
check "bob end code 200"                    has "$Bo" "DISCONNECTED last=200"
[ "$NO_AUDIO" = 1 ] || check "received audio written" test -s "$LOGS/bob/ivr_test_rx.wav"

echo "[2] incoming call rejected"
call rejected 'w 3500\nh\nw 3000\nq\n' 'w 6000\nq\n'
check "alice 603 Decline"                   has "$LOGS/rejected.alice.log" "DISCONNECTED last=603"
check "bob 603 Decline"                     has "$LOGS/rejected.bob.log"   "DISCONNECTED last=603"

echo "[3] caller cancels before answer"
call cancelled 'w 7000\nq\n' 'w 2500\nh\nw 1500\nq\n'
check "alice 487"                           has "$LOGS/cancelled.alice.log" "DISCONNECTED last=487"
check "bob 487"                             has "$LOGS/cancelled.bob.log"   "DISCONNECTED last=487"

echo "[4] BLF against the mock PBX"
"$PY" -I "$MOCK" "$IP" 5070 --seconds 16 > "$LOGS/blf.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/blf.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 1500\nb 101\nw 7000\nB 0\nw 1500\nq\n" | limit 30 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/blf.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
L="$LOGS/blf.alice.log"
check "registered"                          has "$L" "\[reg\] acc=0 code=200"
check "Ready -> AVAILABLE"                  has "$L" 'AVAILABLE "Ready"'
check "On the phone -> BUSY"                has "$L" 'BUSY "On the phone"'
check "Ringing -> RINGING"                  has "$L" 'RINGING "Ringing"'
check "On hold -> HOLD"                     has "$L" 'HOLD "On hold"'
check "Unavailable -> OFFLINE"              has "$L" 'OFFLINE "Unavailable"'
check "un-SUBSCRIBE on remove"              has "$LOGS/blf.mock.log" "SUBSCRIBE #2 expires=0"

echo "[5] Fail2Ban: wrong password -> one REGISTER pair, then silence for 75 s"
"$PY" -I "$MOCK" "$IP" 5070 --auth-fail --seconds 80 > "$LOGS/fail2ban.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/fail2ban.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 1500\nb 101\nw 75000\nq\n" | limit 90 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/fail2ban.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
M="$LOGS/fail2ban.mock.log"
check "401 reported to the app"             has "$LOGS/fail2ban.alice.log" "code=401"
check "exactly 2 REGISTERs (no retry)"      has "$M" "totals: {'REGISTER': 2}"
check "no SUBSCRIBE with a failed account"  bash -c "! grep -aq SUBSCRIBE '$M'"

echo "[6] INVITE from the PBX: P-Asserted-Identity, Alert-Info and the PBX call id reach the app"
"$PY" -I "$MOCK" "$IP" 5070 --invite --seconds 14 > "$LOGS/pai.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/pai.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 5000\nh\nw 3000\nq\n" | limit 20 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/pai.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
P="$LOGS/pai.alice.log"
check "incoming call from the mock PBX"     has "$P" "\[incoming\]"
check "P-Asserted-Identity reported"        has "$P" 'pai=\["Reception" <sip:035551234@'
check "Alert-Info reported"                 has "$P" 'alert=\[<http://example.invalid/ring>;info=alert-internal\]'
check "X-Asterisk-Linkedid as PBX call id"  has "$P" 'pbx=\[1700000000.42\]'
check "declined with 603"                   has "$LOGS/pai.mock.log" "INVITE -> 603"

echo "[7] blind transfer (REFER): accepted -> the call ends; refused -> the call stays until hangup"
"$PY" -I "$MOCK" "$IP" 5070 --invite --refer 200 --seconds 14 > "$LOGS/xfer-ok.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/xfer-ok.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 3000\na\nw 1500\nt 200\nw 3000\nq\n" | limit 20 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/xfer-ok.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
X="$LOGS/xfer-ok.alice.log"
check "answered the PBX call"               has "$X" "CONFIRMED"
check "REFER to the target sent"            has "$LOGS/xfer-ok.mock.log" "Refer-To: sip:200@"
check "transfer reported done (200, final)" has "$X" "\[transfer\] call=0 code=200 final=1"
check "call ended after the transfer"       has "$X" "DISCONNECTED last=200"
check "BYE sent to the PBX"                 has "$LOGS/xfer-ok.mock.log" "<- BYE"
"$PY" -I "$MOCK" "$IP" 5070 --invite --refer 486 --seconds 14 > "$LOGS/xfer-fail.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/xfer-fail.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 3000\na\nw 1500\nt 200\nw 2500\ns\nh\nw 1500\nq\n" | limit 20 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/xfer-fail.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
Y="$LOGS/xfer-fail.alice.log"
check "transfer reported failed (486)"      has "$Y" "\[transfer\] call=0 code=486 final=1"
check "call still up after the failure"     has "$Y" "codec=PCMU"
check "BYE after the user hangs up"         has "$LOGS/xfer-fail.mock.log" "<- BYE"

echo "[8] MWI (voicemail): message-summary SUBSCRIBE after REGISTER, counts reach the app"
"$PY" -I "$MOCK" "$IP" 5070 --seconds 10 > "$LOGS/mwi.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/mwi.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 4000\nq\n" | limit 20 env IVR_MWI=1 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/mwi.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
W="$LOGS/mwi.alice.log"
check "MWI NOTIFY sent by the PBX"          has "$LOGS/mwi.mock.log" "NOTIFY MWI 2/5"
check "2 new / 5 old reported"              has "$W" "\[mwi\] acc=0 new=2 old=5"
check "then 0 new / 7 old reported"         has "$W" "\[mwi\] acc=0 new=0 old=7"
check "Message-Account reported"            has "$W" "new=2 old=5 account=sip:\*97@"

echo "[9] Fail2Ban: the password changes on the PBX while subscribed (MWI + 2 BLF) -> one failed SUBSCRIBE, no more"
"$PY" -I "$MOCK" "$IP" 5070 --sub-expires 6 --auth-fail-after 6 --seconds 16 > "$LOGS/pwchange.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/pwchange.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 1500\nb 101\nb 102\nw 18000\nq\n" | limit 30 env IVR_MWI=1 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/pwchange.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
Z="$LOGS/pwchange.alice.log"
check "subscribed before the change"        bash -c "grep -aq 'AVAILABLE \"Ready\"' '$Z' && grep -aq 'new=2 old=5' '$Z'"
check "subscriptions stopped"               has "$Z" "subscriptions stopped"
check "extensions back to UNKNOWN"          has "$Z" "\[blf\] buddy=1 UNKNOWN"
check "after the change: 1 challenged SUBSCRIBE, no other request" \
                                            has "$LOGS/pwchange.mock.log" "late: {'SUBSCRIBE': 1, 'SUBSCRIBE with auth': 1}"

echo "[10] Fail2Ban: a re-REGISTER is rejected while subscribed -> subscriptions stop without another request"
"$PY" -I "$MOCK" "$IP" 5070 --auth-fail-after 5 --seconds 14 > "$LOGS/regrej.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/regrej.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 1500\nb 101\nw 4000\nr\nw 9000\nq\n" | limit 25 env IVR_MWI=1 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/regrej.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
R="$LOGS/regrej.alice.log"
check "401 reported to the app"             has "$R" "code=401"
check "subscriptions stopped"               has "$R" "subscriptions stopped"
check "no SUBSCRIBE after the rejection"    bash -c "grep -a 'late:' '$LOGS/regrej.mock.log' | grep -qv SUBSCRIBE"
# the manual REGISTER on a registered account sends no un-REGISTER first: one challenged attempt, not two
check "one rejected attempt (no un-REGISTER)" bash -c "grep -a 'late:' '$LOGS/regrej.mock.log' | grep -qE \"'REGISTER with auth': 1[,}]\""

echo "[24] after the rejection the user REGISTERs with the right password -> MWI and BLF subscribe again"
"$PY" -I "$MOCK" "$IP" 5070 --auth-fail-after 5 --auth-ok-after 9 --seconds 19 > "$LOGS/recover.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/recover.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 1500\nb 101\nw 4000\nr\nw 5500\nr\nw 5000\nq\n" | limit 30 env IVR_MWI=1 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/recover.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
V="$LOGS/recover.alice.log"
check "subscriptions stopped after the 401"  has "$V" "subscriptions stopped"
check "extension UNKNOWN while stopped"      bash -c "sed -n '/subscriptions stopped/,/code=200 OK expires=300/p' '$V' | grep -aq '\[blf\] buddy=[0-9]* UNKNOWN'"
check "nothing sent while rejected"          bash -c "grep -a 'late:' '$LOGS/recover.mock.log' | grep -qv SUBSCRIBE"
check "registered again"                     test "$(grep -ac 'code=200 OK expires=300 active=1' "$V")" = 2
check "MWI subscribed again (once)"          bash -c "grep -a 'recovered:' '$LOGS/recover.mock.log' | grep -qE \"'SUBSCRIBE event=message-summary': 1[,}]\""
check "BLF subscribed again (once)"          bash -c "grep -a 'recovered:' '$LOGS/recover.mock.log' | grep -qE \"'SUBSCRIBE event=presence': 1[,}]\""
check "extension state after the recovery"   bash -c "sed -n '/subscriptions stopped/,\$p' '$V' | grep -aq '\[blf\] buddy=[0-9]* AVAILABLE'"
check "voicemail counts after the recovery"  bash -c "sed -n '/subscriptions stopped/,\$p' '$V' | grep -aq 'new=2 old=5'"

echo "[11] redirect (302) an unanswered call to voicemail; a URI that could inject a header is refused"
"$PY" -I "$MOCK" "$IP" 5070 --invite --seconds 10 > "$LOGS/redirect.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/redirect.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 3000\nf sip:a>b@x\nf *97\nw 2000\nq\n" | limit 20 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/redirect.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
D="$LOGS/redirect.alice.log"
check "unsafe target refused by the engine"  has "$D" "! redirect failed"
check "302 sent to the PBX"                  has "$LOGS/redirect.mock.log" "INVITE -> 302"
check "Contact names the voicemail number"   has "$LOGS/redirect.mock.log" "redirect Contact: <sip:\*97@"
check "call reported closed with 302"        has "$D" "DISCONNECTED last=302"
check "exactly one final response"           test "$(grep -acE 'INVITE -> [2-6][0-9]{2}' "$LOGS/redirect.mock.log")" = 1   # 180 is provisional

echo "[12] call waiting: bob's call is held while alice answers carol, then resumed"
mkdir -p "$LOGS/carol"
# I <n>: alice answers each call once it has arrived (run 36: on a slow machine bob's INVITE came after a fixed wait)
( cd "$LOGS/alice" && printf "x\nI 1\nw 500\na\nw 2500\nk 0\no 1\nI 2\nw 500\nk 1\na\nw 3000\ns\nh\nw 1500\nk 0\no 0\nw 2500\ns\nh\nw 1500\nq\n" \
    | limit 40 "$SPIKE" alice "$IP" udp srtp 5091 > "$LOGS/cw.alice.log" 2>&1 ) &
alice=$!
sleep 1
( cd "$LOGS/bob" && printf "x\nw 800\nc sip:alice@$IP:5091\nw 22000\nq\n" | limit 40 "$SPIKE" bob "$IP" udp srtp 5092 > "$LOGS/cw.bob.log" 2>&1 ) &
bob=$!
( cd "$LOGS/carol" && printf "x\nw 5000\nc sip:alice@$IP:5091\nw 14000\nq\n" | limit 40 "$SPIKE" carol "$IP" udp srtp 5093 > "$LOGS/cw.carol.log" 2>&1 )
wait "$alice" "$bob" 2>/dev/null
C="$LOGS/cw.alice.log"
check "second call rang during the first"   has "$C" "\[incoming\] acc=0 call=1"
check "bob held, then resumed"              bash -c "grep -aq 'remote_hold=1' '$LOGS/cw.bob.log' && grep -a 'remote_hold' '$LOGS/cw.bob.log' | tail -1 | grep -q 'remote_hold=0'"
check "carol answered while bob was held"   has "$LOGS/cw.carol.log" "CONFIRMED"
check "audio sent to carol"                 grep -aqE "call 1 .*tx_bytes=[1-9]" "$C"
check "carol's call ended (200)"            has "$LOGS/cw.carol.log" "DISCONNECTED last=200"
check "bob's call still up after carol"     grep -aqE "call 0 .*tx_bytes=[1-9]" "$C"
check "bob's call ended by alice (200)"     has "$LOGS/cw.bob.log" "DISCONNECTED last=200"

echo "[13] attended transfer: the PBX call is held, a consultation call is made, then REFER with Replaces"
"$PY" -I "$MOCK" "$IP" 5070 --invite --refer 200 --seconds 16 > "$LOGS/attxfer.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/attxfer.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 3000\na\nw 1500\no 1\nw 1000\nc 200\nw 2000\nk 0\nT 1\nw 3500\nq\n" | limit 25 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/attxfer.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
T="$LOGS/attxfer.alice.log"
check "consultation call answered"          has "$T" "\[call\] 1 CONFIRMED"
check "Refer-To carries Replaces"           has "$LOGS/attxfer.mock.log" "Refer-To: <sip:200@.*[?&]Replaces="
check "Replaces names the consultation call" has "$LOGS/attxfer.mock.log" "Replaces dialog matches an answered call"
check "transfer reported done (200, final)" has "$T" "\[transfer\] call=0 code=200 final=1"
check "first call ended"                    has "$T" "\[call\] 0 DISCONNECTED"
check "consultation call ended by the PBX"  has "$T" "\[call\] 1 DISCONNECTED"

echo "[14] unsolicited MWI (no SUBSCRIBE, as Asterisk with mailboxes on the endpoint): taken only for the account's Contact"
"$PY" -I "$MOCK" "$IP" 5070 --unsolicited-mwi --seconds 9 > "$LOGS/umwi.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/umwi.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 6000\nq\n" | limit 20 env IVR_MWI=1 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/umwi.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
"$PY" -I "$MOCK" "$IP" 5070 --unsolicited-mwi --seconds 7 > "$LOGS/umwi-off.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/umwi-off.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 4000\nq\n" | limit 20 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/umwi-off.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
U="$LOGS/umwi.alice.log"
check "NOTIFY to the Contact answered 200"   has "$LOGS/umwi.mock.log" "unsolicited MWI to contact -> 200"
check "3 new / 4 old reported"               has "$U" "\[mwi\] acc=0 new=3 old=4"
check "NOTIFY to another user not taken"     bash -c "! grep -aq 'unsolicited MWI to unknown user -> 200' '$LOGS/umwi.mock.log' && ! grep -aq 'new=9' '$U'"
check "not taken without MWI on the account" bash -c "! grep -aq 'unsolicited MWI to contact -> 200' '$LOGS/umwi-off.mock.log' && ! grep -aq '\[mwi\]' '$LOGS/umwi-off.alice.log'"

echo "[15] manual re-REGISTER with the right password, then disconnect"
"$PY" -I "$MOCK" "$IP" 5070 --seconds 9 > "$LOGS/rereg.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/rereg.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 1500\nr\nw 1500\nu\nw 1500\nq\n" | limit 20 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/rereg.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
check "registered twice"                     test "$(grep -ac 'code=200 OK expires=300 active=1' "$LOGS/rereg.alice.log")" = 2
check "exactly 3 REGISTERs (no un-REGISTER in between)" has "$LOGS/rereg.mock.log" "totals: {'REGISTER': 3}"
check "disconnect unregistered (expires 0)"  has "$LOGS/rereg.alice.log" "code=200 OK expires=0 active=0"

echo "[16] DTMF as SIP INFO (PBX with dtmf_mode=info): INFO bodies to the PBX, a bad digit refused, RFC 4733 still works after"
"$PY" -I "$MOCK" "$IP" 5070 --invite --seconds 12 > "$LOGS/info.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/info.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 3000\na\nw 1500\ni 15#\nw 1000\ni 1x\nw 500\nh\nw 1000\nq\n" | limit 20 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/info.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
call info2 'w 4000\na\nw 9000\nq\n' 'w 6000\ni 7\nw 1500\nd 8\nw 2500\nh\nw 1000\nq\n'
check "INFO 1, 5, # in order"                bash -c "grep -a '    INFO ' '$LOGS/info.mock.log' | sed 's/.*Signal=\([^ ]*\).*/\1/' | tr -d '\n' | grep -qx '15#'"
check "INFO body type dtmf-relay"            has "$LOGS/info.mock.log" "INFO application/dtmf-relay Signal=1 Duration=250"
check "bad digit refused, nothing sent"      bash -c "grep -aq '! dtmf info failed' '$LOGS/info.alice.log' && [ \$(grep -ac '    INFO ' '$LOGS/info.mock.log') = 3 ]"
check "INFO digit received by the peer"      has "$LOGS/info2.bob.log" "\[dtmf\] call=0 '7'"
check "RFC 4733 digit right after INFO"      has "$LOGS/info2.bob.log" "\[dtmf\] call=0 '8'"

echo "[17] received REFER (the PBX transfers us): nothing dialed until the user chooses; follow, decline, busy target, unsafe target"
"$PY" -I "$MOCK" "$IP" 5070 --invite --send-refer "sip:300@$IP:5070" --seconds 16 > "$LOGS/rxref-ok.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/rxref-ok.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 3000\na\nw 4500\ny\nw 3000\nh\nw 1000\nq\n" | limit 22 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/rxref-ok.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
R="$LOGS/rxref-ok.alice.log"; RM="$LOGS/rxref-ok.mock.log"
check "REFER reported to the app"            has "$R"  "\[refer\] call=0 target=sip:300@"
# baresip writes the account's ;transport=udp into the URI; pjsua sends on the account's bound transport without it
check "first call held, target dialed"       bash -c "grep -aq '200 OK to re-INVITE (hold)' '$RM' && grep -aq '200 OK to INVITE sip:300@' '$RM'"
check "progress to the PBX as sipfrag"       bash -c "grep -aq 'sipfrag: SIP/2.0 100 Trying' '$RM' && grep -aq 'sipfrag: SIP/2.0 200 OK' '$RM'"
check "new call up, first call ended"        bash -c "grep -aq '\[call\] 1 CONFIRMED' '$R' && grep -aq '\[call\] 0 DISCONNECTED' '$R'"
# pjsua reports CONNECTING once when the call is answered; none may follow the REFER
check "no transfer status, no CONNECTING"    bash -c "! grep -aq '\[transfer\]' '$R' && awk '/\[refer\]/{r=1} r && /\[call\] 0 CONNECTING/{f=1} END{exit f}' '$R'"
"$PY" -I "$MOCK" "$IP" 5070 --invite --send-refer "sip:300@$IP:5070" --seconds 14 > "$LOGS/rxref-no.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/rxref-no.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 3000\na\nw 4500\nn\nw 1000\ni 5\nw 1500\nh\nw 1000\nq\n" | limit 22 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/rxref-no.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
RM="$LOGS/rxref-no.mock.log"
check "declined: sipfrag 603"                has "$RM" "sipfrag: SIP/2.0 603 "
check "declined: nothing dialed"             bash -c "grep -aq 'totals:' '$RM' && ! grep -a 'totals:' '$RM' | grep -q INVITE"
check "declined: the call goes on (DTMF)"    has "$RM" "INFO application/dtmf-relay Signal=5"
"$PY" -I "$MOCK" "$IP" 5070 --invite --send-refer "sip:486@$IP:5070" --seconds 16 > "$LOGS/rxref-busy.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/rxref-busy.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 3000\na\nw 4500\ny\nw 2500\nk 0\no 0\nw 1500\nh\nw 1000\nq\n" | limit 22 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/rxref-busy.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
R="$LOGS/rxref-busy.alice.log"; RM="$LOGS/rxref-busy.mock.log"
check "busy target: new call 486, sipfrag 486" bash -c "grep -aq '\[call\] 1 DISCONNECTED last=486' '$R' && grep -aq 'sipfrag: SIP/2.0 486' '$RM'"
check "busy target: first call resumed"      bash -c "grep -aq '200 OK to re-INVITE (resume)' '$RM' && grep -aq '<- BYE #1' '$RM'"
"$PY" -I "$MOCK" "$IP" 5070 --invite --send-refer "sip:300@$IP:5070;transport=tcp" --seconds 12 > "$LOGS/rxref-bad.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/rxref-bad.mock.log"
( cd "$LOGS/alice" && printf "x\nr\nw 3000\na\nw 4500\nh\nw 1000\nq\n" | limit 20 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/rxref-bad.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
RM="$LOGS/rxref-bad.mock.log"
# refused with a NOTIFY 603 after 202 (baresip) or with 603 to the REFER itself (pjsua)
check "other transport refused, not asked"   bash -c "! grep -aq '\[refer\]' '$LOGS/rxref-bad.alice.log' && grep -aqE 'sipfrag: SIP/2.0 603|<- REFER -> 603' '$RM' && ! grep -a 'totals:' '$RM' | grep -q INVITE"

if [ "$NO_AUDIO" = 1 ]; then
  echo "[18]-[22] skipped: IVR_NO_TEST_AUDIO=1 (an engine build without the test audio files, e.g. pjsua with a null sound device)"
else
echo "[18] echo test and microphone level: the source plays back on the call speaker; refused during a call; level 0 when idle"
mkdir -p "$LOGS/echo"
( cd "$LOGS/echo" && printf "x\nL\ne 1\nw 1500\nL\ne 0\nw 800\nL\ne 0\nq\n" | limit 15 "$SPIKE" alice "$IP" udp none 5091 > "$LOGS/echo.alice.log" 2>&1 )
E="$LOGS/echo.alice.log"
check "echo test started and stopped"        bash -c "grep -aq '^echo=1' '$E' && grep -aq '^echo=0' '$E' && ! grep -aq '! echo test failed' '$E'"
check "level while the test runs (tone)"     bash -c "[ \"\$(grep -a '\[level\]' '$E' | sed -n 2p | awk '{print \$2}')\" -gt 150 ]"
check "level 0 before and after"             bash -c "[ \"\$(grep -a '\[level\]' '$E' | sed -n '1p;3p' | awk '{print \$2}' | tr '\n' ' ')\" = '0 0 ' ]"
check "microphone played back (WAV)"         bash -c "[ \$(wc -c < '$LOGS/echo/ivr_test_rx.wav') -gt 20000 ]"
call echo2 'w 4000\na\nw 6000\nq\n' 'w 5500\nL\ne 1\nw 500\nh\nw 1000\nq\n'
E="$LOGS/echo2.alice.log"
check "level during a call"                  bash -c "[ \"\$(grep -a '\[level\]' '$E' | head -1 | awk '{print \$2}')\" -gt 150 ]"
check "echo test refused during a call"      bash -c "grep -aq '! echo test failed' '$E' && grep -aq '^echo=0' '$E'"

echo "[19] echo cancellation (WebRTC AEC3): bob's 440 Hz comes back into alice's microphone 60 ms later at half level"
echo "     (a simulated room); alice's own voice is 1000 Hz. Measured in what bob receives, over the last 4 s"
echo_call() { # name, alice's processing flags
  mkdir -p "$LOGS/$1-a" "$LOGS/$1-b"
  ( cd "$LOGS/$1-b" && export IVR_TEST_TONE=440 && printf "x\nw 4000\na\nw 12000\nq\n" \
      | limit 25 "$SPIKE" bob "$IP" udp srtp 5092 > "$LOGS/$1.bob.log" 2>&1 ) &
  local bob=$!
  sleep 1
  ( cd "$LOGS/$1-a" && export IVR_TEST_TONE=1000 IVR_TEST_ECHO=1 && printf "x\nP $2\nw 800\nc sip:bob@$IP:5092\nw 11000\nh\nw 1000\nq\n" \
      | limit 25 "$SPIKE" alice "$IP" udp srtp 5091 > "$LOGS/$1.alice.log" 2>&1 )
  wait "$bob" 2>/dev/null
  sleep 1
}
tone_db() { # name, frequency -> dBFS in what bob received
  "$PY" -I "$ROOT/mac/scripts/wav_tones.py" "$LOGS/$1-b/ivr_test_rx.wav" --last 4 "$2" 2>/dev/null | awk '{print $2}'
}
echo_call aec-off 0
echo_call aec-on 1
OFF_E="$(tone_db aec-off 440)"; OFF_N="$(tone_db aec-off 1000)"; ON_E="$(tone_db aec-on 440)"; ON_N="$(tone_db aec-on 1000)"
echo "  dBFS at bob: echo ${OFF_E:-?} -> ${ON_E:-?}, alice's voice ${OFF_N:-?} -> ${ON_N:-?}"
check "EC accepted by the engine"            bash -c "grep -aq '^processing=1' '$LOGS/aec-on.alice.log' && ! grep -aq '! audio processing failed' '$LOGS/aec-on.alice.log'"
check "echo heard without EC"                awk "BEGIN { exit !(\"$OFF_E\" != \"\" && $OFF_E + 0 > -30) }"
check "echo removed with EC (30 dB or more)" awk "BEGIN { exit !(\"$ON_E\" != \"\" && \"$OFF_E\" != \"\" && $ON_E + 0 < $OFF_E - 30) }"
check "alice's voice kept with EC (6 dB)"    awk "BEGIN { exit !(\"$ON_N\" != \"\" && \"$OFF_N\" != \"\" && $ON_N + 0 > $OFF_N - 6) }"

echo "[20] call recording: one WAV with both sides (bob 440 Hz, alice's microphone 1000 Hz); stopped by the user, by the"
echo "     hang-up, and while muted (no microphone in the file); refused without a call and when already recording"
mkdir -p "$LOGS/rec-a" "$LOGS/rec-b"
( cd "$LOGS/rec-b" && export IVR_TEST_TONE=440 && printf "x\nw 4000\na\nw 20000\nq\n" \
    | limit 30 "$SPIKE" bob "$IP" udp srtp 5092 > "$LOGS/rec.bob.log" 2>&1 ) &
bob=$!
sleep 1
( cd "$LOGS/rec-a" && export IVR_TEST_TONE=1000 \
    && printf "x\nW early.wav\nw 800\nc sip:bob@$IP:5092\nw 5500\nW rec1.wav\nW again.wav\nw 4000\nZ\nw 500\nW rec2.wav\nm\nw 3000\nm\nZ\nW rec3.wav\nw 2500\nh\nw 1000\nq\n" \
    | limit 30 "$SPIKE" alice "$IP" udp srtp 5091 > "$LOGS/rec.alice.log" 2>&1 )
wait "$bob" 2>/dev/null
RA="$LOGS/rec.alice.log"
wav_info() { "$PY" -I "$ROOT/mac/scripts/wav_tones.py" "$LOGS/rec-a/$1" --info 2>/dev/null; }
wav_db() { "$PY" -I "$ROOT/mac/scripts/wav_tones.py" "$LOGS/rec-a/$1" --last 2 "$2" 2>/dev/null | awk '{print $2}'; }
secs() { wav_info "$1" | sed -n 's/.*seconds=\([0-9.]*\).*/\1/p'; }
R1F="$(wav_db rec1.wav 440)"; R1N="$(wav_db rec1.wav 1000)"; R2F="$(wav_db rec2.wav 440)"; R2N="$(wav_db rec2.wav 1000)"
echo "  rec1 $(wav_info rec1.wav) far ${R1F:-?} mic ${R1N:-?} dBFS; rec2 (muted) far ${R2F:-?} mic ${R2N:-?}; rec3 $(wav_info rec3.wav)"
check "refused without a call, and twice"    bash -c "[ \$(grep -ac '! record failed' '$RA') = 2 ] && [ \$(grep -ac '^record=1' '$RA') = 3 ] && [ ! -e '$LOGS/rec-a/early.wav' ] && [ ! -e '$LOGS/rec-a/again.wav' ]"
check "stopped recording: complete WAV, ~4 s" bash -c "wav_info() { '$PY' -I '$ROOT/mac/scripts/wav_tones.py' \"\$1\" --info; }; wav_info '$LOGS/rec-a/rec1.wav' | grep -qE 'rate=(48000|16000) channels=1 complete=1'"
check "length follows the call (3.5-5 s)"   awk "BEGIN { s = \"$(secs rec1.wav)\" + 0; exit !(s >= 3.5 && s <= 5) }"
check "both sides in the file"              awk "BEGIN { exit !(\"$R1F\" != \"\" && \"$R1N\" != \"\" && $R1F + 0 > -24 && $R1N + 0 > -24) }"
check "muted: far end only"                 awk "BEGIN { exit !(\"$R2F\" != \"\" && \"$R2N\" != \"\" && $R2F + 0 > -24 && $R2N + 0 < -60) }"
check "hang-up ends it: complete WAV"       bash -c "'$PY' -I '$ROOT/mac/scripts/wav_tones.py' '$LOGS/rec-a/rec3.wav' --info | grep -q 'complete=1' && grep -aq 'DISCONNECTED last=200' '$RA'"

echo "[21] in-band DTMF: the digits are tones in alice's audio (decoded from what bob receives), queued while one plays,"
echo "     sent while muted, in alice's recording; no RFC 4733 event; a full queue and a bad digit are refused"
mkdir -p "$LOGS/ib-a" "$LOGS/ib-b"
( cd "$LOGS/ib-b" && export IVR_TEST_TONE=440 && printf "x\nw 4000\na\nw 14000\nq\n" \
    | limit 25 "$SPIKE" bob "$IP" udp srtp 5092 > "$LOGS/ib.bob.log" 2>&1 ) &
bob=$!
sleep 1
( cd "$LOGS/ib-a" && export IVR_TEST_TONE=300 \
    && printf "x\nw 800\nc sip:bob@$IP:5092\nw 5500\nW rec.wav\nD 15\nD 9#\nw 1500\nm\nD *0D7\nw 2000\nZ\nD %065d\nD x\nh\nw 1000\nq\n" 0 \
    | limit 25 "$SPIKE" alice "$IP" udp srtp 5091 > "$LOGS/ib.alice.log" 2>&1 )
wait "$bob" 2>/dev/null
IA="$LOGS/ib.alice.log"
IB_HEARD="$("$PY" -I "$ROOT/mac/scripts/wav_tones.py" "$LOGS/ib-b/ivr_test_rx.wav" --dtmf 2>/dev/null)"
IB_REC="$("$PY" -I "$ROOT/mac/scripts/wav_tones.py" "$LOGS/ib-a/rec.wav" --dtmf 2>/dev/null)"
echo "  digits heard by bob: ${IB_HEARD:-none}; in alice's recording: ${IB_REC:-none}"
check "bob hears 159#*0D7 (muted for *0D7)"  test "$IB_HEARD" = "159#*0D7"
check "no RFC 4733 event at bob"            bash -c "! grep -aq '\[dtmf\]' '$LOGS/ib.bob.log'"
check "the digits are in alice's recording" test "$IB_REC" = "159#*0D7"
# error codes differ: ENOSPC / EINVAL (baresip), PJ_ETOOMANY / PJ_EINVAL (pjsua)
check "full queue and bad digit refused"    bash -c "grep -aqE '! dtmf inband failed: (28|70010)' '$IA' && grep -aqE '! dtmf inband failed: (22|70004)' '$IA' && [ \$(grep -ac '! dtmf inband failed' '$IA') = 2 ]"

echo "[22] conference: alice (1000 Hz) calls bob (440 Hz, Opus 48 kHz) and carol (600 Hz, G.711 8 kHz), then merges the"
echo "     calls: bob and carol hear each other only in the conference; when bob hangs up, carol's call goes on"
mkdir -p "$LOGS/cf-a" "$LOGS/cf-b" "$LOGS/cf-c"
( cd "$LOGS/cf-b" && export IVR_TEST_TONE=440 && printf "x\nw 4000\na\nw 20000\nq\n" \
    | limit 30 "$SPIKE" bob "$IP" udp srtp 5092 > "$LOGS/cf.bob.log" 2>&1 ) &
bob=$!
( cd "$LOGS/cf-c" && export IVR_TEST_TONE=600 IVR_TEST_CODECS=PCMU && printf "x\nI 1\nw 500\na\nw 7000\ns\nw 9000\nq\n" \
    | limit 30 "$SPIKE" carol "$IP" udp srtp 5093 > "$LOGS/cf.carol.log" 2>&1 ) &
carol=$!
sleep 1
( cd "$LOGS/cf-a" && export IVR_TEST_TONE=1000 \
    && printf "x\nw 800\nc sip:bob@$IP:5092\nw 4200\nc sip:carol@$IP:5093\nw 5000\nJ 0\nJ 0 1\nw 5000\nk 0\nh\nw 2000\nk 1\nh\nw 1000\nq\n" \
    | limit 30 "$SPIKE" alice "$IP" udp srtp 5091 > "$LOGS/cf.alice.log" 2>&1 )
wait "$bob" "$carol" 2>/dev/null
CA="$LOGS/cf.alice.log"
cf_db() { "$PY" -I "$ROOT/mac/scripts/wav_tones.py" "$LOGS/$1/ivr_test_rx.wav" "${@:3}" "$2" 2>/dev/null | awk '{print $2}'; }
B_PRE="$(cf_db cf-b 600 --last 2 --skip-last 5.5)"; B_IN="$(cf_db cf-b 600 --last 2)"; B_AL="$(cf_db cf-b 1000 --last 2)"
C_PRE="$(cf_db cf-c 440 --last 2 --skip-last 7.5)"; C_IN="$(cf_db cf-c 440 --last 2 --skip-last 2)"; C_AL="$(cf_db cf-c 1000 --last 2 --skip-last 2)"
C_AFT="$(cf_db cf-c 440 --last 1.5)"; C_AFT_AL="$(cf_db cf-c 1000 --last 1.5)"
C_RATE="$("$PY" -I "$ROOT/mac/scripts/wav_tones.py" "$LOGS/cf-c/ivr_test_rx.wav" --info 2>/dev/null | sed -n 's/.*rate=\([0-9]*\).*/\1/p')"
echo "  dBFS: carol at bob ${B_PRE:-?} -> ${B_IN:-?} (alice ${B_AL:-?}); bob at carol (${C_RATE:-?} Hz) ${C_PRE:-?} -> ${C_IN:-?} (alice ${C_AL:-?}), after bob left ${C_AFT:-?} (alice ${C_AFT_AL:-?})"
lt() { awk "BEGIN { exit !(\"$1\" != \"\" && $1 + 0 < $2) }"; }
gt() { awk "BEGIN { exit !(\"$1\" != \"\" && $1 + 0 > $2) }"; }
check "one call alone refused, two joined"   bash -c "grep -aqE '! conference failed: (22|70004)' '$CA' && grep -aq 'conference join 2 calls' '$CA' && [ \$(grep -ac '! conference failed' '$CA') = 1 ]"
# baresip plays at the codec's rate; pjsua's sound device runs at the conference rate (16 kHz): its stats name the codec
check "carol's leg is G.711 (8 kHz)"          bash -c "[ '$C_RATE' = 8000 ] || grep -aq 'codec=PCMU/8000' '$LOGS/cf.carol.log'"
check "before the merge: they do not hear each other" bash -c "$(declare -f lt); lt '$B_PRE' -40 && lt '$C_PRE' -40"
check "conference: bob hears carol"          gt "$B_IN" -24
check "conference: carol hears bob (48 -> 8 kHz)" gt "$C_IN" -24
check "conference: both still hear alice"    bash -c "$(declare -f gt); gt '$B_AL' -24 && gt '$C_AL' -24"
check "bob left: carol's call goes on, without bob" bash -c "$(declare -f lt gt); lt '$C_AFT' -40 && gt '$C_AFT_AL' -24 && grep -aq '\[call\] 1 DISCONNECTED last=200' '$CA'"
fi   # NO_AUDIO

echo "[23] caller ID choice: P-Preferred-Identity and X- headers reach the PBX; other headers and bad values are dropped"
"$PY" -I "$MOCK" "$IP" 5070 --seconds 12 > "$LOGS/cid.mock.log" 2>&1 &
mock=$!; mock_ready "$LOGS/cid.mock.log"
H1='H P-Preferred-Identity: <sip:035551234@ivr.top>|P-Preferred-Identity: <sip:999@ivr.top>|X-IVRTOP-Test: 7|Via-Evil: x|P-Asserted-Identity: <sip:1@x>'
H2='H P-Preferred-Identity: sip:035551234@ivr.top|P-Preferred-Identity: <sip:1@x>, <sip:2@x>'
( cd "$LOGS/alice" && printf "x\nr\nw 1500\n$H1\nc 100\nw 2000\nh\nw 800\n$H2\nc 101\nw 2000\nh\nw 800\nH\nc 102\nw 2000\nh\nw 800\nq\n" | limit 25 "$SPIKE" alice "$IP:5070" udp none 5091 > "$LOGS/cid.alice.log" 2>&1 )
wait "$mock" 2>/dev/null
CM="$LOGS/cid.mock.log"
check "three calls reached the PBX"          bash -c "grep -aq '200 OK to INVITE sip:100@' '$CM' && grep -aq '200 OK to INVITE sip:101@' '$CM' && grep -aq '200 OK to INVITE sip:102@' '$CM'"
check "chosen caller ID sent"                has "$CM" "INVITE header P-Preferred-Identity: <sip:035551234@ivr.top>"
check "only the first caller ID, only once"  test "$(grep -ac 'INVITE header P-Preferred-Identity' "$CM")" = 1
check "X- header sent, not on later calls"   test "$(grep -ac "INVITE header X-IVRTOP-Test: 7" "$CM")" = 1
check "other headers dropped"                bash -c "! grep -aqiE 'INVITE header (Via-Evil|P-Asserted-Identity)' '$CM'"

echo
echo "passed: $PASS  failed: $FAIL  (logs: $LOGS)"
[ "$FAIL" = 0 ]
