import XCTest
@testable import IVRTOPCore

final class BlfTests: XCTestCase {
    func testEngineValues() {
        XCTAssertEqual(BlfState(engineValue: 0), .unknown)
        XCTAssertEqual(BlfState(engineValue: 1), .available)
        XCTAssertEqual(BlfState(engineValue: 2), .busy)
        XCTAssertEqual(BlfState(engineValue: 3), .ringing)
        XCTAssertEqual(BlfState(engineValue: 4), .offline)
        XCTAssertEqual(BlfState(engineValue: 5), .onHold)
        XCTAssertEqual(BlfState(engineValue: 99), .unknown)
        XCTAssertEqual(BlfState.onHold.rawValue, "OnHold")   // the Windows enum name (Blf_OnHold string)
    }

    func testParse() {
        let r = BlfExtensions.parse(" 101, 102 103;104\n101,,  *97 ops.desk ")
        XCTAssertEqual(r.list, ["101", "102", "103", "104", "*97", "ops.desk"])
        XCTAssertEqual(r.invalid, 0)
        let bad = BlfExtensions.parse("101, 1 0 2, דנה, a@b, <sip:x>, " + String(repeating: "9", count: 33))
        XCTAssertEqual(bad.list, ["101", "1", "0", "2"])
        XCTAssertEqual(bad.invalid, 4)
        XCTAssertEqual(BlfExtensions.parse("").list, [])
        let many = (1...300).map(String.init).joined(separator: ",")
        XCTAssertEqual(BlfExtensions.parse(many).list.count, BlfExtensions.maxCount)
    }

    func testUri() {
        var a = SipAccount(displayName: "", phoneNumber: "", username: "100", domain: "pbx.example.com")
        a.transport = .tls
        XCTAssertEqual(BlfExtensions.uri("101", account: a), "sip:101@pbx.example.com;transport=tls")
        a.port = 5080
        a.transport = .auto
        XCTAssertEqual(BlfExtensions.uri("101", account: a), "sip:101@pbx.example.com:5080")
    }

    func testSettingsKeepOnlyValidExtensions() throws {
        let json = #"{"blfExtensions": ["101", "101", "bad one", 7, "*97"]}"#
        let s = try JSONDecoder().decode(AppSettings.self, from: Data(json.utf8))
        XCTAssertEqual(s.blfExtensions, ["101", "*97"])
        var t = AppSettings()
        t.blfExtensions = ["201", "202"]
        let back = try JSONDecoder().decode(AppSettings.self, from: JSONEncoder().encode(t))
        XCTAssertEqual(back.blfExtensions, ["201", "202"])
    }
}
