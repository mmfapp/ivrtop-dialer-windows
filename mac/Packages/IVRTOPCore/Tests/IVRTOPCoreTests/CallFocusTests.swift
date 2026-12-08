import XCTest
@testable import IVRTOPCore

final class CallFocusTests: XCTestCase {
    private let a = UUID(), b = UUID(), c = UUID()

    func testSecondCallWaitsAndThirdIsRefused() {
        var f = CallFocus()
        XCTAssertTrue(f.add(a))
        XCTAssertTrue(f.add(b))
        XCTAssertEqual(f.focused, a)
        XCTAssertEqual(f.other, b)
        XCTAssertTrue(f.isFull)
        XCTAssertFalse(f.add(c))
        XCTAssertFalse(f.contains(c))
        XCTAssertTrue(f.add(a))          // the same call twice changes nothing
        XCTAssertEqual(f.count, 2)
    }

    func testAnsweringTheWaitingCallSwapsThem() {
        var f = CallFocus()
        f.add(a); f.add(b)
        f.bringToFront(b)
        XCTAssertEqual(f.focused, b)
        XCTAssertEqual(f.other, a)
        f.bringToFront(b)                // already in front
        XCTAssertEqual(f.focused, b)
        f.bringToFront(c)                // not in play
        XCTAssertEqual(f.focused, b)
        XCTAssertEqual(f.other, a)
    }

    func testFrontCallEndsAndTheOtherMovesUp() {
        var f = CallFocus()
        f.add(a); f.add(b)
        f.remove(a)
        XCTAssertEqual(f.focused, b)
        XCTAssertNil(f.other)
        f.remove(c)                      // unknown: nothing
        XCTAssertEqual(f.count, 1)
        f.remove(b)
        XCTAssertEqual(f.count, 0)
        XCTAssertTrue(f.add(c))
        XCTAssertEqual(f.focused, c)
    }

    func testWaitingCallEndsAndTheFrontStays() {
        var f = CallFocus()
        f.add(a); f.add(b)
        f.remove(b)
        XCTAssertEqual(f.focused, a)
        XCTAssertNil(f.other)
    }

    func testCallWaitingSettingDefaultsOnAndDecodes() throws {
        XCTAssertTrue(AppSettings().callWaiting)
        let off = try JSONDecoder().decode(AppSettings.self, from: Data(#"{"callWaiting":false}"#.utf8))
        XCTAssertFalse(off.callWaiting)
        let bad = try JSONDecoder().decode(AppSettings.self, from: Data(#"{"callWaiting":"no"}"#.utf8))
        XCTAssertTrue(bad.callWaiting)
    }

    func testPolicyBusyOnlyWithoutCallWaiting() {
        let s = AppSettings()
        XCTAssertEqual(s.decide(IncomingContext(callerNumber: "0501234567", activeCallCount: 1, callWaitingEnabled: true)).kind, .ring)
        let busy = s.decide(IncomingContext(callerNumber: "0501234567", activeCallCount: 1, callWaitingEnabled: false))
        XCTAssertEqual(busy.kind, .reject)
        XCTAssertEqual(busy.reason, "busy")
    }
}
