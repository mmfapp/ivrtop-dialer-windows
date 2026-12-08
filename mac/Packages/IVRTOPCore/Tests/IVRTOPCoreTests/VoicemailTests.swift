import XCTest
@testable import IVRTOPCore

final class VoicemailTests: XCTestCase {
    func testNegativeCountsBecomeZero() {
        XCTAssertEqual(VoicemailStatus(newMessages: -1, oldMessages: -5), VoicemailStatus(newMessages: 0, oldMessages: 0))
    }

    func testNotifyOnlyWhenNewMessagesGoUp() {
        let two = VoicemailStatus(newMessages: 2, oldMessages: 5)
        XCTAssertTrue(VoicemailStatus.shouldNotify(previous: nil, current: two))            // first report with messages
        XCTAssertFalse(VoicemailStatus.shouldNotify(previous: nil, current: .init(newMessages: 0, oldMessages: 3)))
        XCTAssertFalse(VoicemailStatus.shouldNotify(previous: two, current: two))           // a refresh repeats the count
        XCTAssertTrue(VoicemailStatus.shouldNotify(previous: two, current: .init(newMessages: 3, oldMessages: 5)))
        XCTAssertFalse(VoicemailStatus.shouldNotify(previous: two, current: .init(newMessages: 1, oldMessages: 6)))  // heard
        XCTAssertFalse(VoicemailStatus.shouldNotify(previous: two, current: .init(newMessages: 0, oldMessages: 7)))
    }
}
