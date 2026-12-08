import XCTest
@testable import IVRTOPCore

/// The decision itself is covered by contracts/test-vectors/incoming-policy.json (SharedVectorsTests); these cover the Mac
/// side: the settings file, rule validation and the helpers the app uses.
final class IncomingPolicyTests: XCTestCase {
    private func decode(_ json: String) throws -> AppSettings {
        try JSONDecoder().decode(AppSettings.self, from: Data(json.utf8))
    }

    func testDefaults() throws {
        let s = try decode("{}")
        XCTAssertFalse(s.dnd.manualOn)
        XCTAssertEqual(s.dnd.action, .silenceRinger)
        XCTAssertTrue(s.dnd.allowFavorites)
        XCTAssertEqual(s.blockMode, .blockList)
        XCTAssertFalse(s.blockAnonymous)
        XCTAssertTrue(s.blockRules.isEmpty)
        XCTAssertEqual(s.decide(IncomingContext(callerNumber: "0501234567")).kind, .ring)
    }

    func testRoundTrip() throws {
        var s = AppSettings()
        s.dnd.manualOn = true
        s.dnd.until = Date(timeIntervalSinceReferenceDate: 820_000_000)
        s.dnd.action = .reject
        s.dnd.repeatCallerMinutes = 5
        s.dnd.schedule = DndSchedule(enabled: true, windows: [DndWindow(day: .friday, from: 22 * 60, to: 7 * 60)])
        s.blockMode = .allowListOnly
        s.blockAnonymous = true
        let t = Date(timeIntervalSinceReferenceDate: 819_000_000)
        s.blockRules = [BlockRule(kind: .exactNumber, pattern: "050-123-4567", note: "spam", createdAt: t),
                        BlockRule(kind: .prefix, pattern: "03", isAllow: true, createdAt: t), BlockRule(kind: .anonymous, createdAt: t)]
        let data = try JSONEncoder().encode(s)
        XCTAssertEqual(try JSONDecoder().decode(AppSettings.self, from: data), s)
        XCTAssertTrue(String(decoding: data, as: UTF8.self).contains(#""from":"22:00""#))   // windows are "HH:mm" in the file
    }

    func testBadRulesAndWindowsAreDroppedOneByOne() throws {
        let s = try decode("""
            {"blockMode":"Everything","blockAnonymous":"yes",
             "blockRules":[{"kind":"Prefix","pattern":""},{"kind":"Prefix","pattern":"--"},{"kind":"Regex","pattern":"0"},
                           {"kind":"ExactNumber","pattern":"050\\u00001234567"},{"kind":"ExactNumber","pattern":"0501234567"},
                           {"kind":"Anonymous","pattern":"ignored"}, 7],
             "dnd":{"manualOn":true,"action":"Explode","repeatCallerMinutes":-4,
                    "schedule":{"enabled":true,"windows":[{"day":"Funday","from":"22:00","to":"07:00"},
                                                          {"day":"Friday","from":"25:00","to":"07:00"},
                                                          {"day":"Friday","from":"22:00","to":"07:00"}]}}}
            """)
        XCTAssertEqual(s.blockMode, .blockList)
        XCTAssertFalse(s.blockAnonymous)
        XCTAssertEqual(s.blockRules.map(\.kind), [.exactNumber, .anonymous])   // an empty prefix would block everyone
        XCTAssertEqual(s.blockRules.last?.pattern, "")
        XCTAssertTrue(s.dnd.manualOn)
        XCTAssertEqual(s.dnd.action, .silenceRinger)
        XCTAssertEqual(s.dnd.repeatCallerMinutes, 0)
        XCTAssertEqual(s.dnd.schedule.windows, [DndWindow(day: .friday, from: 22 * 60, to: 7 * 60)])
    }

    func testRedirectActionsAreKept() throws {
        XCTAssertEqual(try decode(#"{"dnd":{"action":"Voicemail"}}"#).dnd.action, .voicemail)
        let fwd = try decode(#"{"dnd":{"action":"Forward","forwardTo":"0501234567"}}"#).dnd
        XCTAssertEqual(fwd.action, .forward)
        XCTAssertEqual(fwd.forwardTo, "0501234567")
        XCTAssertEqual(try decode(#"{"dnd":{"action":"Reject"}}"#).dnd.action, .reject)
        // a forward target with a control character (it would reach a SIP header) is dropped
        XCTAssertNil(try decode(#"{"dnd":{"action":"Forward","forwardTo":"050\r\nX: 1"}}"#).dnd.forwardTo)
    }

    func testForwardTargetValidation() {
        XCTAssertEqual(DndSettings.validForwardTarget(" 052-111 2222 "), "052-111 2222")
        XCTAssertEqual(DndSettings.validForwardTarget("200"), "200")
        XCTAssertEqual(DndSettings.validForwardTarget("*97"), "*97")
        XCTAssertNil(DndSettings.validForwardTarget(""))
        XCTAssertNil(DndSettings.validForwardTarget("   "))
        XCTAssertNil(DndSettings.validForwardTarget("call me"))
        XCTAssertNil(DndSettings.validForwardTarget("100,,5"))           // a post-dial part cannot be redirected
        XCTAssertNil(DndSettings.validForwardTarget("050\u{0007}1234567"))
        XCTAssertNil(DndSettings.validForwardTarget(String(repeating: "1", count: 65)))
    }

    func testDndRedirectNeedsATarget() {
        var s = AppSettings()
        s.dnd.manualOn = true
        s.dnd.action = .voicemail
        XCTAssertEqual(s.decide(IncomingContext(voicemailNumber: "*97", callerNumber: "0501234567")).kind, .redirectVoicemail)
        XCTAssertEqual(s.decide(IncomingContext(voicemailNumber: "*97", callerNumber: "0501234567")).target, "*97")
        XCTAssertNotEqual(s.decide(IncomingContext(callerNumber: "0501234567")).kind, .redirectVoicemail)
        s.dnd.action = .forward
        XCTAssertNotEqual(s.decide(IncomingContext(callerNumber: "0501234567")).kind, .forward)
        s.dnd.forwardTo = "0521112222"
        let d = s.decide(IncomingContext(callerNumber: "0501234567"))
        XCTAssertEqual(d.kind, .forward)
        XCTAssertEqual(d.target, "0521112222")
    }

    func testManualDndExpires() {
        var d = DndSettings()
        let now = Date()
        d.manualOn = true
        XCTAssertTrue(d.isManualActive(at: now))
        d.until = now.addingTimeInterval(60)
        XCTAssertTrue(d.isManualActive(at: now))
        XCTAssertFalse(d.isManualActive(at: now.addingTimeInterval(61)))
        d.manualOn = false
        XCTAssertFalse(d.isManualActive(at: now))
    }

    func testParseTime() {
        XCTAssertEqual(DndWindow.parseTime("07:00"), 420)
        XCTAssertEqual(DndWindow.parseTime("7:05"), 425)
        XCTAssertEqual(DndWindow.parseTime(" 23:59 "), 1439)
        for bad in ["24:00", "12:60", "12", "12:5", "a:00", "-1:00", "12:00:00", "", "١٢:٠٠"] {
            XCTAssertNil(DndWindow.parseTime(bad), bad)
        }
        XCTAssertEqual(DndWindow.formatTime(425), "07:05")
    }

    func testAnonymousCaller() {
        XCTAssertTrue(BlockListEvaluator.isAnonymousCaller(uriUser: nil, displayName: nil))
        XCTAssertTrue(BlockListEvaluator.isAnonymousCaller(uriUser: " Anonymous ", displayName: nil))
        XCTAssertTrue(BlockListEvaluator.isAnonymousCaller(uriUser: "0501234567", displayName: "Private"))
        XCTAssertFalse(BlockListEvaluator.isAnonymousCaller(uriUser: "0501234567", displayName: "Unknown"))
        XCTAssertFalse(BlockListEvaluator.isAnonymousCaller(uriUser: "101", displayName: "Reception"))
    }

    func testPatternValidation() {
        XCTAssertTrue(BlockRule.isValidPattern("+972 50-123-4567", kind: .exactNumber))
        XCTAssertTrue(BlockRule.isValidPattern("", kind: .anonymous))
        XCTAssertFalse(BlockRule.isValidPattern("", kind: .prefix))
        XCTAssertFalse(BlockRule.isValidPattern("abc", kind: .exactNumber))
        XCTAssertFalse(BlockRule.isValidPattern(String(repeating: "1", count: 65), kind: .exactNumber))
    }

    func testWeekdayIndexMatchesDotNet() {
        XCTAssertEqual(Weekday.sunday.index, 0)
        XCTAssertEqual(Weekday.saturday.index, 6)
        XCTAssertEqual(Weekday.at(-1), .saturday)
        XCTAssertEqual(Weekday.at(7), .sunday)
    }
}
