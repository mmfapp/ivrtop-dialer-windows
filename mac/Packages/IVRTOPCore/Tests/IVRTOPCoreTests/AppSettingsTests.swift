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

    func testEchoCancellationDefaultsOnAndDecodes() throws {
        XCTAssertTrue(AppSettings().echoCancellation)
        XCTAssertEqual(AppSettings().engineAudioFlags, 1)          // IVR_AUDIO_EC
        XCTAssertTrue(try decode("{}").echoCancellation)            // older settings files: on
        let off = try decode(#"{"echoCancellation":false}"#)
        XCTAssertFalse(off.echoCancellation)
        XCTAssertEqual(off.engineAudioFlags, 0)
        XCTAssertTrue(try decode(#"{"echoCancellation":"no"}"#).echoCancellation)   // wrong type: the default
    }

    func testRingOnBothDevicesDecodes() throws {
        XCTAssertFalse(AppSettings().ringOnBothDevices)
        XCTAssertTrue(try decode(#"{"ringOnBothDevices":true}"#).ringOnBothDevices)
        XCTAssertFalse(try decode(#"{"ringOnBothDevices":1}"#).ringOnBothDevices)
    }

    func testRingPlan() {
        let speaker = "BuiltInSpeakerDevice", headset = "AppleUSBAudioEngine:Jabra:Evolve:1234:1"
        var s = AppSettings()
        s.ringerVolume = 0.5
        s.ringerDeviceUID = speaker
        s.outputDeviceUID = headset
        let both = [speaker, headset]
        // off: the ringer only
        XCTAssertEqual(RingPlan.targets(s, connectedOutputs: both, defaultOutput: speaker),
                       [RingPlan.Target(deviceUID: speaker, volume: 0.5)])
        s.ringOnBothDevices = true
        XCTAssertEqual(RingPlan.targets(s, connectedOutputs: both, defaultOutput: speaker),
                       [RingPlan.Target(deviceUID: speaker, volume: 0.5), RingPlan.Target(deviceUID: headset, volume: 0.3)])
        // the headset unplugged: the ringer only
        XCTAssertEqual(RingPlan.targets(s, connectedOutputs: [speaker], defaultOutput: speaker).count, 1)
        // the ringer unplugged: it falls back to the default output, the headset still rings
        XCTAssertEqual(RingPlan.targets(s, connectedOutputs: [headset], defaultOutput: headset),
                       [RingPlan.Target(deviceUID: nil, volume: 0.5)])
        XCTAssertEqual(RingPlan.targets(s, connectedOutputs: [headset, "Other"], defaultOutput: "Other"),
                       [RingPlan.Target(deviceUID: nil, volume: 0.5), RingPlan.Target(deviceUID: headset, volume: 0.3)])
        // the same device for both, directly or through the system default: it rings once
        s.ringerDeviceUID = headset
        XCTAssertEqual(RingPlan.targets(s, connectedOutputs: both, defaultOutput: speaker).count, 1)
        s.ringerDeviceUID = nil
        XCTAssertEqual(RingPlan.targets(s, connectedOutputs: both, defaultOutput: headset).count, 1)
        // no call device chosen (the system default): nothing more
        s.outputDeviceUID = nil
        XCTAssertEqual(RingPlan.targets(s, connectedOutputs: both, defaultOutput: speaker).count, 1)
    }

    func testRoundTrip() throws {
        var s = AppSettings()
        s.ringtone = "soft"
        s.ringerVolume = 0.4
        s.inputDeviceUID = "BuiltInMicrophoneDevice"
        s.outputDeviceUID = "AppleUSBAudioEngine:Jabra:Evolve:1234:1"
        s.ringerDeviceUID = "BuiltInSpeakerDevice"
        s.keypadTones = false
        s.ringOnBothDevices = true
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
