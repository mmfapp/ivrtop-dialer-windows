import XCTest
@testable import IVRTOPCore

final class AutoDetectTests: XCTestCase {
    private func split(_ s: String) -> String {
        let r = AutoDetect.splitHostPort(s)
        return "\(r.host)|\(r.port.map(String.init) ?? "-")"
    }

    func testSplitHostPort() {
        XCTAssertEqual(split("pbx.example.com"), "pbx.example.com|-")
        XCTAssertEqual(split(" sip:pbx.example.com:5080/ "), "pbx.example.com|5080")
        XCTAssertEqual(split("SIPS:pbx.example.com"), "pbx.example.com|-")
        XCTAssertEqual(split("[2001:db8::1]:5062"), "2001:db8::1|5062")
        XCTAssertEqual(split("[2001:db8::1]"), "2001:db8::1|-")
        XCTAssertEqual(split("2001:db8::1"), "2001:db8::1|-")          // bare IPv6: no port
        XCTAssertEqual(split("pbx:99999"), "pbx:99999|-")              // not a port
        XCTAssertEqual(split("pbx:0"), "pbx:0|-")
    }

    func testCandidatesWithoutSrv() {
        let c = AutoDetect.candidates(domain: "pbx.example.com", explicitPort: nil, srv: [:], requireTls: false)
        XCTAssertEqual(c, [DetectionCandidate(.tls, "pbx.example.com", 5061, .default),
                           DetectionCandidate(.tcp, "pbx.example.com", 5060, .default),
                           DetectionCandidate(.udp, "pbx.example.com", 5060, .default)])
        XCTAssertEqual(AutoDetect.candidates(domain: "pbx.example.com", explicitPort: nil, srv: [:], requireTls: true),
                       [DetectionCandidate(.tls, "pbx.example.com", 5061, .default)])
    }

    func testCandidatesWithSrvAndExplicitPort() {
        let srv: [SipTransport: [SrvRecord]] = [
            .udp: [SrvRecord(target: "sbc1.example.net", port: 5060, priority: 10, weight: 50)],
            .tls: [SrvRecord(target: "sbc1.example.net", port: 5061, priority: 10, weight: 50),
                   SrvRecord(target: "bad host;x=1", port: 5061, priority: 20, weight: 0)],   // not a host name: skipped
        ]
        let c = AutoDetect.candidates(domain: "example.net", explicitPort: nil, srv: srv, requireTls: false)
        XCTAssertEqual(c, [DetectionCandidate(.tls, "sbc1.example.net", 5061, .srv),
                           DetectionCandidate(.tcp, "example.net", 5060, .default),
                           DetectionCandidate(.udp, "sbc1.example.net", 5060, .srv)])
        // An explicit port skips SRV (like Windows) and tries every transport on that port.
        let e = AutoDetect.candidates(domain: "pbx", explicitPort: 5080, srv: srv, requireTls: false)
        XCTAssertEqual(e.map(\.transport), [.tls, .tcp, .udp])
        XCTAssertTrue(e.allSatisfy { $0.port == 5080 && $0.source == .explicit && $0.host == "pbx" })
    }

    func testAtMostTwoRegistersOnePerTransport() {
        let reachable = [DetectionCandidate(.tls, "a", 5061, .srv), DetectionCandidate(.tls, "b", 5061, .srv),
                         DetectionCandidate(.tcp, "a", 5060, .default), DetectionCandidate(.udp, "a", 5060, .default)]
        XCTAssertEqual(AutoDetect.registerOrder(reachable).map(\.host), ["a", "a"])
        XCTAssertEqual(AutoDetect.registerOrder(reachable).map(\.transport), [.tls, .tcp])
        XCTAssertEqual(AutoDetect.maxRegisterAttempts, 2)
        XCTAssertTrue([401, 403, 407].allSatisfy(AutoDetect.isAuthFailure))
        XCTAssertFalse([200, 404, 408, 500].contains(where: AutoDetect.isAuthFailure))
    }

    func testProbeAccountAndApply() {
        let srvTls = DetectionCandidate(.tls, "sbc1.example.net", 5061, .srv)
        let p = AutoDetect.probeAccount(srvTls, domain: "example.net", username: "101", authUsername: nil)
        XCTAssertEqual(p.transport, .tls)
        XCTAssertEqual(p.srtp, .optional)
        XCTAssertEqual(p.registrar, "sbc1.example.net:5061")
        XCTAssertEqual(SipUri.engineConfig(p).registrarUri, "sip:sbc1.example.net:5061;transport=tls")
        XCTAssertEqual(SipUri.engineConfig(p).idUri, "\"101\" <sip:101@example.net>")

        let plainUdp = AutoDetect.probeAccount(DetectionCandidate(.udp, "example.net", 5060, .default), domain: "example.net",
                                               username: "101", authUsername: "auth101")
        XCTAssertNil(plainUdp.registrar)
        XCTAssertEqual(plainUdp.srtp, .disabled)
        XCTAssertEqual(SipUri.engineConfig(plainUdp).authUsername, "auth101")

        var acc = SipAccount(displayName: "101", username: "101", domain: "example.net")
        AutoDetect.apply(DetectionCandidate(.tcp, "example.net", 5060, .default), to: &acc)
        XCTAssertEqual(acc.transport, .tcp)
        XCTAssertNil(acc.registrar)
        AutoDetect.apply(srvTls, to: &acc)
        XCTAssertEqual(acc.transport, .tls)
        XCTAssertEqual(acc.srtp, .optional)
        XCTAssertEqual(acc.registrar, "sbc1.example.net:5061")
    }

    func testSrvRdata() {
        // priority 10, weight 60, port 5061, "sbc1.example.net."
        var bytes: [UInt8] = [0, 10, 0, 60, 0x13, 0xC5]
        for label in ["sbc1", "example", "net"] { bytes.append(UInt8(label.utf8.count)); bytes += Array(label.utf8) }
        bytes.append(0)
        XCTAssertEqual(AutoDetect.parseSrvRdata(bytes), SrvRecord(target: "sbc1.example.net", port: 5061, priority: 10, weight: 60))
        XCTAssertNil(AutoDetect.parseSrvRdata(Array(bytes.dropLast())))              // no root label
        XCTAssertNil(AutoDetect.parseSrvRdata([0, 0, 0, 0, 0, 0, 0]))                 // "." = no service
        XCTAssertNil(AutoDetect.parseSrvRdata([0, 0, 0, 0, 0x13, 0xC4, 9, 0x61]))     // label longer than the data
        let label = Array("a\r\nVia:x".utf8)
        var evil: [UInt8] = [0, 0, 0, 0, 0x13, 0xC4, UInt8(label.count)]
        evil += label
        evil.append(0)
        XCTAssertNil(AutoDetect.parseSrvRdata(evil))                                  // not a host name
        XCTAssertNil(AutoDetect.parseSrvRdata([1, 2, 3]))
    }

    func testSrvSortAndTargets() {
        let sorted = AutoDetect.sortSrv([SrvRecord(target: "c", port: 1, priority: 20, weight: 100),
                                         SrvRecord(target: "a", port: 1, priority: 10, weight: 10),
                                         SrvRecord(target: "b", port: 1, priority: 10, weight: 90)])
        XCTAssertEqual(sorted.map(\.target), ["b", "a", "c"])
        XCTAssertTrue(AutoDetect.isValidSrvTarget("sip-1.ivr.top"))
        XCTAssertFalse(AutoDetect.isValidSrvTarget("-bad.example"))
        XCTAssertFalse(AutoDetect.isValidSrvTarget("a..b"))
        XCTAssertFalse(AutoDetect.isValidSrvTarget("."))
        XCTAssertFalse(AutoDetect.isValidSrvTarget("פבקס.example"))
    }
}
