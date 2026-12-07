import XCTest
@testable import IVRTOPCore

final class CallHistoryTests: XCTestCase {
    private let account = UUID()

    private func record(_ number: String, _ direction: CallDirection = .outgoing, _ outcome: CallOutcome = .answered,
                        name: String? = nil, minutesAgo: Double = 0, seen: Bool = true) -> CallRecord {
        CallRecord(accountId: account, direction: direction, outcome: outcome, remoteNumber: number, remoteDisplayName: name,
                   startedAt: Date(timeIntervalSince1970: 1_800_000_000 - minutesAgo * 60), seen: seen)
    }

    func testRecordFromSession() {
        let fsm = CallStateMachine()
        let s = fsm.create(direction: .incoming, accountId: account, remoteUri: "sip:0501234567@pbx", remoteNumber: "0501234567",
                           displayName: "Dana")
        fsm.fire(s.id, .incoming)
        fsm.fire(s.id, .disconnected, sipStatus: 487, reason: "Request Terminated")
        let r = CallRecord(session: s)
        XCTAssertEqual(r.id, s.id)
        XCTAssertEqual(r.outcome, .missed)
        XCTAssertTrue(r.isMissed)
        XCTAssertFalse(r.seen)
        XCTAssertEqual(r.duration, 0)
        XCTAssertEqual(r.title, "Dana")
        XCTAssertEqual(r.sipStatus, 487)
    }

    func testDuration() {
        var r = record("100")
        r.answeredAt = Date(timeIntervalSince1970: 1000)
        r.endedAt = Date(timeIntervalSince1970: 1065)
        XCTAssertEqual(r.duration, 65)
        r.endedAt = Date(timeIntervalSince1970: 900)       // clock changed: never negative
        XCTAssertEqual(r.duration, 0)
    }

    func testAddingKeepsNewestFirstAndCaps() {
        var list: [CallRecord] = []
        for i in 0..<(CallHistory.maxRecords + 5) { list = CallHistory.adding(record("\(i)"), to: list) }
        XCTAssertEqual(list.count, CallHistory.maxRecords)
        XCTAssertEqual(list.first?.remoteNumber, "\(CallHistory.maxRecords + 4)")
        var again = list[3]
        again.outcome = .busy
        let replaced = CallHistory.adding(again, to: list)
        XCTAssertEqual(replaced.count, CallHistory.maxRecords)
        XCTAssertEqual(replaced.first, again)
        XCTAssertEqual(replaced.filter { $0.id == again.id }.count, 1)
    }

    func testFilterAndSearch() {
        let list = [
            record("0501234567", .incoming, .missed, name: "Dana Cohen", seen: false),
            record("+972-3-555-1234", .incoming, .answered),
            record("100", .outgoing, .answered, name: "Office"),
            record("*72", .outgoing, .failed),
        ]
        XCTAssertEqual(CallHistory.filter(list, .all, search: "").count, 4)
        XCTAssertEqual(CallHistory.filter(list, .missed, search: "").map(\.remoteNumber), ["0501234567"])
        XCTAssertEqual(CallHistory.filter(list, .incoming, search: "").count, 2)
        XCTAssertEqual(CallHistory.filter(list, .outgoing, search: "").count, 2)
        XCTAssertEqual(CallHistory.filter(list, .all, search: "dana").count, 1)          // name, any case
        XCTAssertEqual(CallHistory.filter(list, .all, search: "  OFFICE ").count, 1)
        XCTAssertEqual(CallHistory.filter(list, .all, search: "555 12").count, 1)        // digits of a formatted number
        XCTAssertEqual(CallHistory.filter(list, .all, search: "*72").map(\.remoteNumber), ["*72"])   // not +972-…
        XCTAssertEqual(CallHistory.filter(list, .all, search: "72").count, 2)                       // digits: both
        XCTAssertEqual(CallHistory.filter(list, .all, search: "(03) 555").count, 0)                 // 03555 is not in 97235551234
        XCTAssertEqual(CallHistory.filter(list, .all, search: "+972 3").count, 1)
        XCTAssertEqual(CallHistory.filter(list, .outgoing, search: "dana").count, 0)
        XCTAssertEqual(CallHistory.filter(list, .all, search: "zzz").count, 0)
        XCTAssertEqual(CallHistory.unseenMissedCount(list), 1)
        XCTAssertEqual(CallHistory.unseenMissedCount(CallHistory.markingMissedSeen(list)), 0)
    }

    func testFileRoundTrip() throws {
        var r = record("0501234567", .incoming, .answered, name: "Dana")
        r.answeredAt = Date(timeIntervalSince1970: 1_800_000_010.5)
        r.endedAt = Date(timeIntervalSince1970: 1_800_000_070.25)
        r.sipCallId = "abc@pbx"
        let list = [r, record("100", minutesAgo: 5)]
        XCTAssertEqual(try CallHistory.decode(CallHistory.encode(list)), list)
    }

    func testDamagedRecordsAreDroppedOneByOne() throws {
        let good = record("100", minutesAgo: 10)
        var json = String(decoding: try CallHistory.encode([good]), as: UTF8.self)
        json.removeLast()   // "]"
        json += #","oops",{"id":"not-a-uuid"},{"direction":"Sideways"}"#
        var bad = record("\u{0007}123")
        bad.id = UUID()
        json += "," + String(decoding: try JSONEncoder().encode(bad), as: UTF8.self)
        var longName = record("200", minutesAgo: 1)
        longName.remoteDisplayName = String(repeating: "x", count: 300)
        json += "," + String(decoding: try JSONEncoder().encode(longName), as: UTF8.self) + "]"

        let list = try CallHistory.decode(Data(json.utf8))
        XCTAssertEqual(list.map(\.remoteNumber), ["200", "100"])     // newest first; bad ones gone
        XCTAssertNil(list[0].remoteDisplayName)                      // an over-long name is dropped, the call is kept
        XCTAssertThrowsError(try CallHistory.decode(Data("{}".utf8)))
    }

    func testPostDialSteps() {
        XCTAssertEqual(PostDial.steps(""), [])
        XCTAssertEqual(PostDial.steps(",,12"), [.pause, .pause, .digits("12")])
        XCTAssertEqual(PostDial.steps(",123,,45"), [.pause, .digits("123"), .pause, .pause, .digits("45")])
        XCTAssertEqual(PostDial.steps(",1-2 3x#,a"), [.pause, .digits("123#"), .pause, .digits("A")])
        XCTAssertEqual(PostDial.steps(","), [.pause])
        // From a parsed number: the dialled part is not included.
        let t = PhoneNumberNormalizer.parse("100,,5")
        XCTAssertEqual(PostDial.steps(SipUri.postDialDigits(t)), [.pause, .pause, .digits("5")])
    }
}
