import XCTest
@testable import IVRTOPCore

final class RecordingTests: XCTestCase {
    private let utc = TimeZone(identifier: "UTC")!
    private let date = Date(timeIntervalSince1970: 1_796_000_000)   // 2026-11-30 00:53:20 UTC

    func testNameLikeWindows() {
        XCTAssertEqual(RecordingName.make(number: "+972 50-123-4567", direction: .incoming, at: date, timeZone: utc),
                       "2026-11-30_00-53-20_in_972501234567.wav")
        XCTAssertEqual(RecordingName.make(number: "201", direction: .outgoing, at: date, timeZone: utc),
                       "2026-11-30_00-53-20_out_201.wav")
    }

    func testNoPathCharactersFromTheNumber() {
        let name = RecordingName.make(number: "../../etc/x;rm *", direction: .incoming, at: date, timeZone: utc)
        XCTAssertEqual(name, "2026-11-30_00-53-20_in_etcxrm.wav")
        XCTAssertFalse(name.contains("/"))
        XCTAssertEqual(RecordingName.make(number: "שלום", direction: .outgoing, at: date, timeZone: utc),
                       "2026-11-30_00-53-20_out_.wav")   // ASCII only: a file name every tool can handle
    }

    func testUniqueDoesNotOverwrite() {
        let folder = URL(fileURLWithPath: "/tmp/rec", isDirectory: true)
        let taken: Set<String> = ["a.wav", "a_2.wav"]
        let url = RecordingName.unique("a.wav", in: folder) { taken.contains($0.lastPathComponent) }
        XCTAssertEqual(url.lastPathComponent, "a_3.wav")
        XCTAssertEqual(RecordingName.unique("b.wav", in: folder) { _ in false }.lastPathComponent, "b.wav")
    }
}
