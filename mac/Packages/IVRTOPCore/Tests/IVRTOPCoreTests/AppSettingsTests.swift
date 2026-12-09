import XCTest
@testable import IVRTOPCore

final class AppSettingsTests: XCTestCase {
    private func decode(_ json: String) throws -> AppSettings {
        try JSONDecoder().decode(AppSettings.self, from: Data(json.utf8))
    }

    func testEmptyFileGivesDefaults() throws {
        XCTAssertEqual(try decode("{}"), AppSettings())
        let d = AppSettings()
        XCTAssertEqual(d.ringtone, "default")
        XCTAssertEqual(d.ringerVolume, 1)
        XCTAssertTrue(d.keypadTones)
        XCTAssertNil(d.inputDeviceUID)
        XCTAssertNil(d.outputDeviceUID)
        XCTAssertNil(d.ringerDeviceUID)
        XCTAssertFalse(d.macContacts)   // opt-in: never asks for Contacts access by itself
    }

    func testMacContactsSettingDecodes() throws {
        XCTAssertTrue(try decode(#"{"macContacts":true}"#).macContacts)
        XCTAssertFalse(try decode(#"{"macContacts":"yes"}"#).macContacts)
        var s = AppSettings()
        s.macContacts = true
        XCTAssertTrue(try JSONDecoder().decode(AppSettings.self, from: JSONEncoder().encode(s)).macContacts)
    }

    func testRoundTrip() throws {
        var s = AppSettings()
        s.ringtone = "soft"
        s.ringerVolume = 0.4
        s.inputDeviceUID = "BuiltInMicrophoneDevice"
        s.outputDeviceUID = "AppleUSBAudioEngine:Jabra:Evolve:1234:1"
        s.ringerDeviceUID = "BuiltInSpeakerDevice"
        s.keypadTones = false
        let data = try JSONEncoder().encode(s)
        XCTAssertEqual(try JSONDecoder().decode(AppSettings.self, from: data), s)
    }

    func testBadValuesFallBackOneByOne() throws {
        let s = try decode("""
            {"ringtone":"../../etc/passwd","ringerVolume":7,"keypadTones":false,
             "inputDeviceUID":"   ","outputDeviceUID":"ok-device","ringerDeviceUID":"bad\\u0000uid","extra":1}
            """)
        XCTAssertEqual(s.ringtone, "default")
        XCTAssertEqual(s.ringerVolume, 1)
        XCTAssertFalse(s.keypadTones)          // a good value next to bad ones is kept
        XCTAssertNil(s.inputDeviceUID)
        XCTAssertEqual(s.outputDeviceUID, "ok-device")
        XCTAssertNil(s.ringerDeviceUID)
    }

    func testWrongTypesFallBack() throws {
        let s = try decode(#"{"ringtone":5,"ringerVolume":"loud","keypadTones":"yes","outputDeviceUID":["x"]}"#)
        XCTAssertEqual(s, AppSettings())
        XCTAssertEqual(try decode(#"{"ringerVolume":-3}"#).ringerVolume, 0)
        XCTAssertEqual(try decode(#"{"ringerVolume":0.25}"#).ringerVolume, 0.25)
    }

    func testOverlongUidIsDropped() throws {
        let long = String(repeating: "a", count: 513)
        XCTAssertNil(try decode("{\"outputDeviceUID\":\"\(long)\"}").outputDeviceUID)
        XCTAssertNotNil(try decode("{\"outputDeviceUID\":\"\(String(long.dropLast()))\"}").outputDeviceUID)
    }

    func testNotAnObjectThrows() {
        XCTAssertThrowsError(try decode("[]"))
    }
}
