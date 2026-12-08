import XCTest
@testable import IVRTOPCore

final class SetupLinkTests: XCTestCase {
    func testPasswordNeverPrinted() throws {
        let list = try SetupLink.parseText("https://ivr.top/dialer/mac?user=101&pass=TopSecret1").get()
        XCTAssertEqual(list.count, 1)
        let d = list[0]
        XCTAssertFalse(d.description.contains("TopSecret1"))
        XCTAssertFalse(String(reflecting: d).contains("TopSecret1"))
        var dumped = ""
        dump(d, to: &dumped)
        XCTAssertFalse(dumped.contains("TopSecret1"))

        let r = ActivationParser.fromURI("ivrtop-dialer://setup?user=101&pass=TopSecret1")
        XCTAssertEqual(r.kind, .setup)
        XCTAssertFalse(r.description.contains("TopSecret1"))
        var dumpedRequest = ""
        dump(r, to: &dumpedRequest)
        XCTAssertFalse(dumpedRequest.contains("TopSecret1"))
    }

    func testLinkMapsToAccount() throws {
        let d = try SetupLink.parseText("https://ivr.top/dialer/mac?user=0501234567&pass=x&transport=tls").get()[0]
        let a = SetupLink.toAccount(d)
        XCTAssertEqual(a.transport, .tls)
        XCTAssertEqual(a.srtp, .optional)
        XCTAssertEqual(a.phoneNumber, "0501234567")
        XCTAssertEqual(a.domain, SetupLink.defaultDomain)
        XCTAssertEqual(a.displayName, "0501234567")

        let ext = SetupLink.toAccount(try SetupLink.parseText("user=101&pass=x&name=Office").get()[0])
        XCTAssertEqual(ext.phoneNumber, "")
        XCTAssertEqual(ext.srtp, .disabled)
        XCTAssertEqual(ext.displayName, "Office")
    }

    func testTooLongTextIsRejected() {
        let long = "user=101&pass=x&name=" + String(repeating: "a", count: 4100)
        XCTAssertEqual(SetupLink.parseText(long), .failure(SetupLinkError("bad-link")))
    }
}

final class SipUriTests: XCTestCase {
    private func account(_ transport: SipTransport = .auto, port: Int? = nil, format: DialNumberFormat = .asTyped, domain: String = "pbx.example.com") -> SipAccount {
        SipAccount(displayName: "Office \"A\"", username: "101", domain: domain, port: port, transport: transport, dialFormat: format)
    }

    func testDestination() {
        let t = PhoneNumberNormalizer.parse("+972-50-123-4567,,12")
        XCTAssertEqual(SipUri.destination(t, account: account(.tls, format: .israeliLocal)), "sip:0501234567@pbx.example.com;transport=tls")
        XCTAssertEqual(SipUri.destination(t, account: account()), "sip:+972501234567@pbx.example.com")
        XCTAssertEqual(SipUri.postDialDigits(t), ",,12")
        XCTAssertEqual(SipUri.destination(PhoneNumberNormalizer.parse("*72"), account: account(port: 5080)), "sip:*72@pbx.example.com:5080")
        XCTAssertEqual(SipUri.destination(PhoneNumberNormalizer.parse("#31#101"), account: account()), "sip:%2331%23101@pbx.example.com")
        XCTAssertEqual(SipUri.destination(PhoneNumberNormalizer.parse("sip:200@other.example.com"), account: account()), "sip:200@other.example.com")
    }

    func testTransferTargetLabel() {
        // the Refer-To of a received REFER, already checked by the engine: only the label is made here
        XCTAssertEqual(SipUri.transferTargetLabel("sip:300@pbx.example.com:5060;transport=udp"), "300")
        XCTAssertEqual(SipUri.transferTargetLabel("SIPS:%2B972501234567@pbx;user=phone"), "+972501234567")
        XCTAssertEqual(SipUri.transferTargetLabel("sip:pbx.example.com"), "pbx.example.com")
        XCTAssertEqual(SipUri.transferTargetLabel("sip:%E2%80%AE200%0A@pbx"), "200")   // bidi override, newline dropped
        XCTAssertEqual(SipUri.transferTargetLabel("sip:" + String(repeating: "9", count: 100) + "@pbx")?.count, 64)
        XCTAssertNil(SipUri.transferTargetLabel("tel:+972501234567"))
        XCTAssertNil(SipUri.transferTargetLabel("http://example.com"))
        XCTAssertNil(SipUri.transferTargetLabel("sip:"))
        XCTAssertNil(SipUri.transferTargetLabel(""))
    }

    func testNameAddr() {
        XCTAssertEqual(SipUri.parseNameAddr("\"משה כהן\" <sip:0501234567@pbx.example.com>").display, "משה כהן")
        XCTAssertEqual(SipUri.parseNameAddr("\"A \\\"B\\\"\" <sip:1@x>").display, "A \"B\"")
        XCTAssertEqual(SipUri.parseNameAddr("Office <sip:101@pbx>").display, "Office")
        XCTAssertNil(SipUri.parseNameAddr("<sip:101@pbx>").display)
        XCTAssertEqual(SipUri.parseNameAddr("<sip:101@pbx>").uri, "sip:101@pbx")
        XCTAssertEqual(SipUri.parseNameAddr("sip:101@pbx").uri, "sip:101@pbx")
        XCTAssertEqual(SipUri.userPart("sip:0501234567@pbx;user=phone"), "0501234567")
        XCTAssertEqual(SipUri.userPart("sip:%2B972501234567@pbx"), "+972501234567")
    }

    func testEngineConfig() {
        var a = account(.tls, port: 5061)
        a.outboundProxy = "proxy.example.com"
        a.srtp = .mandatory
        let c = SipUri.engineConfig(a)
        XCTAssertEqual(c.idUri, "\"Office \\\"A\\\"\" <sip:101@pbx.example.com>")
        XCTAssertEqual(c.registrarUri, "sip:pbx.example.com;transport=tls")
        XCTAssertEqual(c.proxyUri, "sip:proxy.example.com;lr;transport=tls")
        XCTAssertEqual(c.authUsername, "101")
        XCTAssertTrue(c.srtpSecureSignaling)
        XCTAssertEqual(SipUri.hostPort(account(domain: "2001:db8::1")), "[2001:db8::1]")
        var srv = account(.tcp)
        srv.registrar = "sip:sbc1.example.net:5070"
        XCTAssertEqual(SipUri.engineConfig(srv).registrarUri, "sip:sbc1.example.net:5070;transport=tcp")
        XCTAssertEqual(SipUri.engineConfig(srv).idUri, "\"Office \\\"A\\\"\" <sip:101@pbx.example.com>")   // the AOR keeps the domain
        srv.registrar = "  "
        XCTAssertEqual(SipUri.engineConfig(srv).registrarUri, "sip:pbx.example.com;transport=tcp")
    }
}

final class CallStateMachineTests: XCTestCase {
    func testOutgoingAnsweredCall() {
        let fsm = CallStateMachine()
        var changes: [CallState] = []
        fsm.onStateChanged = { changes.append($0.to) }
        let s = fsm.create(direction: .outgoing, accountId: UUID(), remoteUri: "sip:101@pbx", remoteNumber: "101", displayName: nil)
        XCTAssertTrue(fsm.fire(s.id, .dial))
        XCTAssertTrue(fsm.fire(s.id, .provisional180, sipStatus: 180))
        XCTAssertTrue(fsm.fire(s.id, .confirmed, sipStatus: 200))
        XCTAssertNotNil(s.answeredAt)
        XCTAssertTrue(fsm.fire(s.id, .hangup))
        XCTAssertTrue(fsm.fire(s.id, .disconnected, sipStatus: 200, reason: "Normal call clearing"))
        XCTAssertEqual(changes, [.calling, .remoteRinging, .active, .ending, .ended])
        XCTAssertEqual(s.outcome, .answered)
        XCTAssertTrue(fsm.activeCalls.isEmpty)
    }

    func testOutcomes() {
        func end(_ dir: CallDirection, _ status: Int, reason: String? = nil, local: Bool = false) -> CallOutcome {
            let fsm = CallStateMachine()
            let s = fsm.create(direction: dir, accountId: UUID(), remoteUri: "", remoteNumber: "1", displayName: nil)
            fsm.fire(s.id, dir == .outgoing ? .dial : .incoming)
            s.hangupRequestedLocally = local
            fsm.fire(s.id, .disconnected, sipStatus: status, reason: reason)
            return s.outcome
        }
        XCTAssertEqual(end(.outgoing, 486), .busy)
        XCTAssertEqual(end(.outgoing, 480), .noAnswer)
        XCTAssertEqual(end(.outgoing, 603), .rejected)
        XCTAssertEqual(end(.outgoing, 503), .failed)
        XCTAssertEqual(end(.outgoing, 487, local: true), .cancelled)
        XCTAssertEqual(end(.incoming, 487, reason: "Call completed elsewhere"), .answeredElsewhere)
        XCTAssertEqual(end(.incoming, 487), .missed)
        XCTAssertEqual(end(.incoming, 603, local: true), .rejected)
    }

    func testBlindTransfer() {
        func answered() -> (CallStateMachine, CallSession) {
            let fsm = CallStateMachine()
            let s = fsm.create(direction: .incoming, accountId: UUID(), remoteUri: "", remoteNumber: "1", displayName: nil)
            fsm.fire(s.id, .incoming)
            fsm.fire(s.id, .answer)
            fsm.fire(s.id, .confirmed, sipStatus: 200)
            return (fsm, s)
        }
        // Accepted: transferring, marked, then the engine ends the call.
        let (fsm, s) = answered()
        XCTAssertFalse(fsm.markTransferred(s.id))                 // not while the call is not being transferred
        XCTAssertTrue(fsm.fire(s.id, .transferStarted))
        XCTAssertEqual(s.state, .transferring)
        XCTAssertTrue(fsm.markTransferred(s.id))
        fsm.fire(s.id, .disconnected, sipStatus: 200, reason: "Normal call clearing")
        XCTAssertEqual(s.outcome, .transferred)
        // Refused: back on hold, the call goes on and ends as answered.
        let (fsm2, s2) = answered()
        fsm2.fire(s2.id, .transferStarted)
        XCTAssertTrue(fsm2.fire(s2.id, .transferFailed, sipStatus: 486))
        XCTAssertEqual(s2.state, .localHold)
        XCTAssertTrue(fsm2.fire(s2.id, .resumeLocal))
        fsm2.fire(s2.id, .disconnected, sipStatus: 200)
        XCTAssertEqual(s2.outcome, .answered)
    }

    func testInvalidTriggerIsIgnored() {
        let fsm = CallStateMachine()
        let s = fsm.create(direction: .outgoing, accountId: UUID(), remoteUri: "", remoteNumber: "1", displayName: nil)
        XCTAssertFalse(fsm.fire(s.id, .confirmed))
        XCTAssertEqual(s.state, .idle)
        XCTAssertNil(CallStateMachine.next(from: .ended, trigger: .disconnected))
        XCTAssertEqual(CallStateMachine.next(from: .active, trigger: .holdLocal), .localHold)
    }

    func testEngineStateMapping() {
        XCTAssertEqual(CallStateMachine.trigger(engineState: 3, lastStatus: 180, hasEarlyMedia: false, direction: .outgoing), .provisional180)
        XCTAssertEqual(CallStateMachine.trigger(engineState: 3, lastStatus: 183, hasEarlyMedia: true, direction: .outgoing), .provisional183)
        XCTAssertNil(CallStateMachine.trigger(engineState: 3, lastStatus: 180, hasEarlyMedia: false, direction: .incoming))
        XCTAssertEqual(CallStateMachine.trigger(engineState: 5, lastStatus: 200, hasEarlyMedia: false, direction: .incoming), .confirmed)
        XCTAssertEqual(CallStateMachine.trigger(engineState: 6, lastStatus: 487, hasEarlyMedia: false, direction: .incoming), .disconnected)
    }
}

final class RegistrationPolicyTests: XCTestCase {
    /// Fail2Ban (CLAUDE.md rule 6): at most 2 authentication failures, then nothing until the user acts.
    func testAuthFailuresStopAfterTwo() {
        var p = RegistrationPolicy(random: { 0 })
        var r = p.handle(code: 401, active: false)
        XCTAssertEqual(r.state, .authFailed)
        XCTAssertEqual(r.action, .retry(after: 30))
        r = p.handle(code: 403, active: false)
        XCTAssertEqual(r.state, .authFailed)
        XCTAssertEqual(r.action, .stop)
        p.userAction()
        XCTAssertEqual(p.handle(code: 407, active: false).action, .retry(after: 30))
        XCTAssertEqual(p.handle(code: 200, active: true).state, .registered)
        XCTAssertEqual(p.authFailures, 0)
    }

    func testUnreachableBacksOff() {
        var p = RegistrationPolicy(random: { 0 })
        XCTAssertEqual(p.handle(code: 408, active: false).action, .retry(after: 1))
        XCTAssertEqual(p.handle(code: 503, active: false).action, .retry(after: 2))
        XCTAssertEqual(p.handle(code: 0, active: false).action, .retry(after: 4))
        XCTAssertEqual(p.handle(code: 404, active: false).action, .stop)
        XCTAssertEqual(p.handle(code: 200, active: false).state, .unregistered)
        XCTAssertEqual(p.handle(code: 200, active: false, accountEnabled: false).state, .disabled)
    }

    func testBackoffIsCapped() {
        var b = ExponentialBackoff(initial: 2, max: 300, random: { 0.999 })
        for _ in 0..<30 { XCTAssertLessThanOrEqual(b.next(), 300) }
    }
}
