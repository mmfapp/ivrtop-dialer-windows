import XCTest
@testable import IVRTOPCore

/// ContactInterchange beyond the shared vectors (contracts/test-vectors/interchange.json): round trips, encodings and the
/// history CSV.
final class InterchangeTests: XCTestCase {
    private let sample = [
        Contact(firstName: "משה", lastName: "כהן", company: "אהבת ישראל", email: "moshe@example.com", notes: "שורה 1\nשורה 2",
                isFavorite: true, phones: [ContactPhone(number: "+972 50-123-4567", label: .mobile),
                                           ContactPhone(number: "03-5551234", label: .work),
                                           ContactPhone(number: "101", label: .extensionNumber)]),
        Contact(firstName: "Dana", lastName: "Levi, Jr", phones: [ContactPhone(number: "02-6543210", label: .home)]),
    ]

    private func fields(_ c: Contact) -> [String] {
        [c.firstName, c.lastName, c.company ?? "", c.email ?? "", c.notes ?? "", c.isFavorite ? "1" : "0"]
            + c.phones.map { "\($0.label.rawValue)=\($0.number)" }
    }

    func testCsvRoundTrip() {
        let back = ContactInterchange.importCsv(ContactInterchange.exportCsv(sample))
        XCTAssertEqual(back.map(fields), sample.map(fields))
    }

    func testVcfRoundTrip() {
        let back = ContactInterchange.importVcf(ContactInterchange.exportVcf(sample))
        // vCard maps an extension to TYPE=WORK, so it comes back as a work number, and it has no favourite field
        // (as on Windows; the CSV keeps it).
        var expected = sample
        expected[0].phones[2].label = .work
        expected[0].isFavorite = false
        XCTAssertEqual(back.map(fields), expected.map(fields))
    }

    func testEncodings() {
        let csv = "Name,Mobile\r\nמשה כהן,050-1234567\r\n"
        var utf16le = Data([0xFF, 0xFE])
        utf16le.append(csv.data(using: .utf16LittleEndian)!)
        var utf16be = Data([0xFE, 0xFF])
        utf16be.append(csv.data(using: .utf16BigEndian)!)
        let withBom = Data([0xEF, 0xBB, 0xBF]) + Data(csv.utf8)
        for data in [Data(csv.utf8), withBom, utf16le, utf16be] {
            let list = ContactInterchange.importCsv(data)
            XCTAssertEqual(list.count, 1)
            XCTAssertEqual(list.first?.firstName, "משה")
            XCTAssertEqual(list.first?.lastName, "כהן")
            XCTAssertEqual(list.first?.phones.first?.number, "050-1234567")
        }
        // Invalid UTF-8 does not throw or drop the file: the bad byte becomes U+FFFD.
        let bad = Data("Name\n".utf8) + Data([0x41, 0xFF, 0x42, 0x0A])
        XCTAssertEqual(ContactInterchange.importCsv(bad).first?.firstName, "A\u{FFFD}B")
    }

    func testGarbageInput() {
        let junk = Data((0..<4096).map { UInt8(truncatingIfNeeded: $0 &* 31 &+ 7) })
        _ = ContactInterchange.importCsv(junk)
        _ = ContactInterchange.importVcf(junk)
        XCTAssertTrue(ContactInterchange.importCsv(Data()).isEmpty)
        XCTAssertTrue(ContactInterchange.importVcf(Data()).isEmpty)
        // An unclosed quote swallows the rest of the file into one field instead of failing.
        XCTAssertEqual(ContactInterchange.parseCsv("a,\"b\nc"), [["a", "b\nc"]])
        // A card without END:VCARD is not imported.
        XCTAssertTrue(ContactInterchange.importVcf(Data("BEGIN:VCARD\nFN:X\n".utf8)).isEmpty)
    }

    func testImportedContactsAreValidatedByTheApp() {
        let csv = "Name,Mobile,Email\nבלי מספר,abc,not an email\n,,\n"
        let list = ContactInterchange.importCsv(Data(csv.utf8)).compactMap(ContactBook.validated)
        XCTAssertEqual(list.count, 1)
        XCTAssertEqual(list[0].phones, [])       // "abc" is not a number
        XCTAssertNil(list[0].email)              // an address with a space is dropped
    }

    func testImportable() {
        let existing = [Contact(firstName: "Dana", phones: [ContactPhone(number: "050-1234567")]), Contact(company: "Acme")]
        let imported = [
            Contact(firstName: "Dana again", phones: [ContactPhone(number: "+972501234567")]),   // the same number: skipped
            Contact(company: "acme"),                                                             // the same name: skipped
            Contact(firstName: "New", phones: [ContactPhone(number: "03-5551234")]),
            Contact(firstName: "Twin", phones: [ContactPhone(number: "035551234")]),             // twice in the file: once
            Contact(firstName: " "),                                                              // nothing to save
            Contact(firstName: "Bare"),
        ]
        let added = ContactBook.importable(imported, existing: existing)
        XCTAssertEqual(added.map(\.displayName), ["New", "Bare"])
        XCTAssertTrue(added.allSatisfy { a in !imported.contains { $0.id == a.id } })   // new ids

        let full = (0..<ContactBook.maxContacts - 1).map { Contact(firstName: "C\($0)") }
        XCTAssertEqual(ContactBook.importable([Contact(firstName: "X"), Contact(firstName: "Y")], existing: full).count, 1)
    }

    func testHistoryCsv() throws {
        let account = UUID()
        let start = try XCTUnwrap(ISO8601DateFormatter().date(from: "2026-12-07T10:05:09Z"))
        let records = [
            CallRecord(accountId: account, direction: .incoming, outcome: .answered, remoteNumber: "0501234567",
                       remoteDisplayName: "Cohen, Dana", startedAt: start, answeredAt: start.addingTimeInterval(2),
                       endedAt: start.addingTimeInterval(65.9), sipStatus: 200),
            CallRecord(accountId: UUID(), direction: .outgoing, outcome: .busy, remoteNumber: "=1+1", startedAt: start,
                       sipStatus: 486),
        ]
        let data = ContactInterchange.exportHistoryCsv(records, accountName: { $0 == account ? "Office" : "" },
                                                       timeZone: try XCTUnwrap(TimeZone(secondsFromGMT: 2 * 3600)))
        XCTAssertTrue(data.starts(with: [0xEF, 0xBB, 0xBF]))
        let text = String(decoding: data.dropFirst(3), as: UTF8.self)
        XCTAssertEqual(text, "Date,Time,Direction,Outcome,Number,Name,DurationSeconds,Account,SipStatus,EndReason\r\n"
                       + "07/12/2026,12:05:09,Incoming,Answered,0501234567,\"Cohen, Dana\",63,Office,200,\r\n"
                       + "07/12/2026,12:05:09,Outgoing,Busy,'=1+1,,0,,486,\r\n")
    }

    func testSplitAndReplace() {
        XCTAssertEqual(ContactInterchange.split("a b c", [" "], maxParts: 2), ["a", "b c"])
        XCTAssertEqual(ContactInterchange.split("a;;b", [";"]), ["a", "", "b"])
        XCTAssertEqual(ContactInterchange.split("", [";"]), [""])
        XCTAssertEqual(ContactInterchange.replacing("TEL:tel:1 Tel:2", "tel:", "", ignoreAsciiCase: true), "1 2")
        XCTAssertEqual(ContactInterchange.replacing("aaa", "aa", "b"), "ba")
        XCTAssertEqual(ContactInterchange.netTrim(" \u{00A0}x y\t\r\n"), "x y")
    }
}
