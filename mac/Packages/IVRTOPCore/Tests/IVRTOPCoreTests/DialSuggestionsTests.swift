import XCTest
@testable import IVRTOPCore

/// The dialer's suggestions (contacts by T9 or number, then recent calls), as the Windows DialerViewModel builds them.
final class DialSuggestionsTests: XCTestCase {
    private let account = UUID()
    private let t = Date(timeIntervalSinceReferenceDate: 819_000_000)

    private func record(_ number: String, name: String? = nil, minutesAgo: Double = 0) -> CallRecord {
        CallRecord(accountId: account, direction: .incoming, outcome: .answered, remoteNumber: number, remoteDisplayName: name,
                   startedAt: t.addingTimeInterval(-minutesAgo * 60))
    }

    private let moshe = Contact(firstName: "Moshe", lastName: "Cohen",
                                phones: [ContactPhone(number: "03-5551234", label: .work), ContactPhone(number: "050-6674321")])
    private let dana = Contact(firstName: "דנה", lastName: "לוי", isFavorite: true, phones: [ContactPhone(number: "0525551000")])
    private let noPhone = Contact(firstName: "Mos", lastName: "Def")

    func testNeedsTwoDigits() {
        XCTAssertTrue(DialSuggestions.build("", contacts: [moshe], history: []).isEmpty)
        XCTAssertTrue(DialSuggestions.build("6", contacts: [moshe], history: []).isEmpty)
        XCTAssertTrue(DialSuggestions.build("*#", contacts: [moshe], history: []).isEmpty)
        XCTAssertFalse(DialSuggestions.build("66", contacts: [moshe], history: []).isEmpty)
    }

    func testContactsByT9AndNumber() {
        // "667" = "Mos": Moshe (by name) and "Mos Def", which has no number and is skipped.
        let byName = DialSuggestions.build("667", contacts: [noPhone, moshe], history: [])
        XCTAssertEqual(byName.map(\.name), ["Moshe Cohen"])
        // The number that contains the digits is offered, else the first one.
        XCTAssertEqual(byName.first?.number, "050-6674321")
        XCTAssertEqual(DialSuggestions.build("26436", contacts: [moshe], history: []).first?.number, "03-5551234")
        XCTAssertEqual(DialSuggestions.build("0525551000", contacts: [dana], history: []).first?.detail, "052-555-1000")
        // Both by number; favourites first.
        let both = DialSuggestions.build("555", contacts: [moshe, dana], history: [])
        XCTAssertEqual(both.map(\.name), ["דנה לוי", "Moshe Cohen"])
        // A Hebrew name: "דנה" = 2 4 2.
        XCTAssertEqual(DialSuggestions.build("242", contacts: [moshe, dana], history: []).map(\.name), ["דנה לוי"])
        XCTAssertEqual(both.map(\.id), [0, 1])
        XCTAssertFalse(both[0].isFromHistory)
    }

    func testRecentCallsAfterContactsWithoutDuplicates() {
        let history = [record("0506674321", name: "Moshe mobile"), record("0501234567", minutesAgo: 1),
                       record("0501234567", name: "Again", minutesAgo: 2), record("*31", minutesAgo: 3)]
        let s = DialSuggestions.build("05", contacts: [moshe], history: history)
        // Moshe's mobile is already listed as the contact; the same number twice in the history is listed once.
        XCTAssertEqual(s.map(\.number), ["050-6674321", "0501234567"])
        XCTAssertEqual(s[1].name, "050-123-4567")      // no name: the formatted number
        XCTAssertTrue(s[1].isFromHistory)
        XCTAssertNil(s[1].contactId)
    }

    func testAtMostEight() {
        let contacts = (0..<12).map { Contact(firstName: "Anna\($0)", phones: [ContactPhone(number: "05012345\($0 + 10)")]) }
        let history = (0..<10).map { record("03123456\($0 + 10)", minutesAgo: Double($0)) }
        XCTAssertEqual(DialSuggestions.build("2662", contacts: contacts, history: history).count, DialSuggestions.maxShown)
        XCTAssertEqual(DialSuggestions.build("123456", contacts: [], history: history).count, 6)   // at most 6 recent calls
    }

    func testKeyLetters() {
        XCTAssertEqual(T9.keyLetters["2"]?.latin, "ABC")
        XCTAssertEqual(T9.keyLetters["7"]?.hebrew, "רשת")
        XCTAssertEqual(T9.keyLetters.count, 10)
    }
}
