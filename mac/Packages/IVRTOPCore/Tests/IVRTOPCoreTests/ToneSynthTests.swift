import XCTest
@testable import IVRTOPCore

final class ToneSynthTests: XCTestCase {
    private func u32(_ d: Data, _ at: Int) -> UInt32 {
        d.subdata(in: at..<at + 4).withUnsafeBytes { UInt32(littleEndian: $0.loadUnaligned(as: UInt32.self)) }
    }

    private func u16(_ d: Data, _ at: Int) -> UInt16 {
        d.subdata(in: at..<at + 2).withUnsafeBytes { UInt16(littleEndian: $0.loadUnaligned(as: UInt16.self)) }
    }

    private func samples(_ d: Data) -> [Int16] {
        d.subdata(in: 44..<d.count).withUnsafeBytes { raw in
            (0..<raw.count / 2).map { Int16(littleEndian: raw.loadUnaligned(fromByteOffset: $0 * 2, as: Int16.self)) }
        }
    }

    func testWavHeader() {
        let d = ToneSynth.ringtone("default")
        XCTAssertEqual(String(decoding: d.prefix(4), as: UTF8.self), "RIFF")
        XCTAssertEqual(String(decoding: d.subdata(in: 8..<16), as: UTF8.self), "WAVEfmt ")
        XCTAssertEqual(u32(d, 4), UInt32(d.count - 8))
        XCTAssertEqual(u16(d, 20), 1)          // PCM
        XCTAssertEqual(u16(d, 22), 1)          // mono
        XCTAssertEqual(u32(d, 24), 44100)
        XCTAssertEqual(u16(d, 34), 16)
        XCTAssertEqual(String(decoding: d.subdata(in: 36..<40), as: UTF8.self), "data")
        XCTAssertEqual(u32(d, 40), UInt32(d.count - 44))
    }

    /// Same lengths as windows/src/IVRTOP.Dialer.Audio/ToneSynth.cs (sum of 44100 * ms / 1000 per part, 2 bytes a sample).
    func testRingtoneLengthsMatchWindows() {
        XCTAssertEqual(ToneSynth.ringtone("default").count, 44 + 2 * (7938 + 2646 + 7938 + 2646 + 14112 + 88200))
        XCTAssertEqual(ToneSynth.ringtone("soft").count, 44 + 2 * (11466 + 3528 + 18522 + 97020))
        XCTAssertEqual(ToneSynth.ringtone("pulse").count, 44 + 2 * (17640 + 8820 + 17640 + 88200))
        XCTAssertEqual(ToneSynth.ringtone("call-waiting").count, 44 + 2 * (8820 + 6615 + 8820 + 220500))
        XCTAssertEqual(ToneSynth.ringtone("no-such-id"), ToneSynth.ringtone("default"))
        XCTAssertEqual(ToneSynth.ringtoneIds.count, 4)
    }

    func testRingtoneIsAudibleWithoutClipping() {
        for id in ToneSynth.ringtoneIds {
            let s = samples(ToneSynth.ringtone(id))
            let peak = s.map { abs(Int($0)) }.max() ?? 0
            XCTAssertGreaterThan(peak, 2000, id)              // quietest is call-waiting, peak about 2900
            XCTAssertLessThan(peak, Int(Int16.max), id)
            XCTAssertEqual(s.first, 0, id)                    // starts at silence: no click when the loop restarts
            XCTAssertEqual(s.last, 0, id)
        }
    }

    func testKeypadTones() {
        for key in "0123456789*#" {
            XCTAssertEqual(ToneSynth.keypadTone(key).count, 44 + 2 * 4851, String(key))
        }
        XCTAssertTrue(ToneSynth.keypadTone("A").isEmpty)
        XCTAssertTrue(ToneSynth.keypadTone("5", ms: 0).count == 44)
    }
}
