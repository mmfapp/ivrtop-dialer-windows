import XCTest
@testable import IVRTOPCore

final class ContactsTests: XCTestCase {
    private let t = Date(timeIntervalSinceReferenceDate: 819_000_000)

    private func contact(_ first: String, last: String = "", company: String? = nil, favorite: Bool = false,
                         phones numbers: [String] = []) -> Contact {
        Contact(firstName: first, lastName: last, company: company, isFavorite: favorite,
                phones: numbers.map { ContactPhone(number: $0) }, updatedAt: t)
    }

    func testPhotoNameIsKeptOnlyWhenItIsAStoredName() throws {
        let good = ContactPhotoRules.newFileName()
        XCTAssertTrue(ContactPhotoRules.isStoredFileName(good))
        var c = contact("Dana", phones: ["101"])
        c.photo = good
        XCTAssertEqual(ContactBook.validated(c)?.photo, good)
        for bad in ["../" + good, "/etc/passwd", "photo.png", good.uppercased(), ""] {
            c.photo = bad
            XCTAssertNil(ContactBook.validated(c)?.photo, bad)
        }
        // contacts.json: kept when valid, dropped when not; an old file without the field reads as no photo
        c.photo = good
        let back = try ContactBook.decode(ContactBook.encode([c]))
        XCTAssertEqual(back.first?.photo, good)
        let json = #"[{"id":"\#(UUID().uuidString)","firstName":"A","phones":[],"photo":"../x.png"}]"#
        XCTAssertNil(try ContactBook.decode(Data(json.utf8)).first?.photo)
        let old = #"[{"id":"\#(UUID().uuidString)","firstName":"A","phones":[]}]"#
        XCTAssertNil(try ContactBook.decode(Data(old.utf8)).first?.photo)
        // imported contacts never carry a photo
        XCTAssertNil(ContactBook.importable([c], existing: []).first?.photo)
    }

    func testNames() {
        XCTAssertEqual(contact("Dana", last: "Levi").displayName, "Dana Levi")
        XCTAssertEqual(contact("Dana", last: "Levi").initials, "DL")
        XCTAssertEqual(contact(" ", company: "Acme").displayName, "Acme")
        XCTAssertEqual(contact("", phones: ["050-123-4567"]).displayName, "050-123-4567")
        XCTAssertEqual(contact("").initials, "?")
        XCTAssertEqual(contact("משה", last: "כהן").initials, "מכ")
    }

    func testFindByNumber() {
        let dana = contact("Dana", phones: ["+972 50-123-4567"])
        let office = contact("Office", phones: ["03-555-1234", "101"])
        let list = [dana, office]
        XCTAssertEqual(ContactBook.find("0501234567", in: list)?.id, dana.id)          // another format, same key
        XCTAssertEqual(ContactBook.find("00972501234567", in: list)?.id, dana.id)
        XCTAssertEqual(ContactBook.find("101", in: list)?.id, office.id)                // an extension
        XCTAssertEqual(ContactBook.find("*31035551234", in: list)?.id, office.id)       // last 9 digits (a dial prefix)
        XCTAssertNil(ContactBook.find("1011", in: list))
        XCTAssertNil(ContactBook.find("anonymous", in: list))
        XCTAssertNil(ContactBook.find("", in: list))
        // the first contact with the number wins
        let other = contact("Other", phones: ["0501234567"])
        XCTAssertEqual(ContactBook.find("0501234567", in: [other, dana])?.id, other.id)

        // The index gives the same answers as the list scan.
        let all = [other, dana, office, contact("Long", phones: ["+1 212 555 0123"])]
        let index = ContactIndex(all)
        for n in ["0501234567", "+972501234567", "101", "*31035551234", "2125550123", "0012125550123", "1011", "", "abc",
                  "035551234", "99035551234"] {
            XCTAssertEqual(index.find(n)?.id, ContactBook.find(n, in: all)?.id, n)
        }
        XCTAssertNil(ContactIndex().find("0501234567"))
    }

    func testSearch() {
        let list = [contact("Dana", last: "Levi", phones: ["0501234567"]), contact("Yossi", company: "Acme Ltd", phones: ["03-555-1234"])]
        XCTAssertEqual(ContactBook.search("dana", in: list).count, 1)
        XCTAssertEqual(ContactBook.search("acme", in: list).first?.firstName, "Yossi")
        XCTAssertEqual(ContactBook.search("555 12", in: list).first?.firstName, "Yossi")
        XCTAssertEqual(ContactBook.search("  ", in: list).count, 2)
        XCTAssertTrue(ContactBook.search("5", in: list).isEmpty)                         // one digit is not a number search
    }

    func testSortedFavoritesFirst() {
        let list = [contact("Zvi"), contact("Avi"), contact("Moshe", favorite: true)]
        XCTAssertEqual(ContactBook.sorted(list).map(\.firstName), ["Moshe", "Avi", "Zvi"])
    }

    func testFromSystemContacts() throws {
        // macOS Contacts give caller names only: cleaned like an imported contact, kept only with a usable number
        let c = try XCTUnwrap(ContactBook.fromSystem(givenName: " משה\u{0007} ", familyName: "כהן", organization: "",
                                                     numbers: ["+972 50-123-4567", "050 1234567", "", "abc", "03-555 1234"]))
        XCTAssertEqual(c.displayName, "כהן")   // a control character makes the field unusable (as an import)
        XCTAssertEqual(c.phones.map(\.number), ["+972 50-123-4567", "03-555 1234"])   // the same number once
        XCTAssertNil(c.company)
        XCTAssertNil(ContactBook.fromSystem(givenName: "No", familyName: "Number", organization: "Shop", numbers: ["", "--"]))
        let company = try XCTUnwrap(ContactBook.fromSystem(givenName: "", familyName: "", organization: "Pizza",
                                                           numbers: ["*1234"]))
        XCTAssertEqual(company.displayName, "Pizza")
        let many = ContactBook.fromSystem(givenName: "A", familyName: "", organization: "",
                                          numbers: (0..<100).map { "05012345\($0 + 10)" })
        XCTAssertEqual(many?.phones.count, ContactBook.maxPhones)
        let index = ContactIndex([c, company])
        XCTAssertEqual(index.find("0501234567")?.displayName, "כהן")
        XCTAssertEqual(index.find("*1234")?.displayName, "Pizza")
    }

    func testValidated() throws {
        let c = try XCTUnwrap(ContactBook.validated(Contact(
            firstName: "  Dana ", lastName: "Le\nvi", email: "bad email", notes: "line 1\nline 2",
            phones: [ContactPhone(number: " 050-123-4567 "), ContactPhone(number: "0501234567"), ContactPhone(number: "abc"),
                     ContactPhone(number: "03\u{0}1234567"), ContactPhone(number: "101", label: .extensionNumber)])))
        XCTAssertEqual(c.firstName, "Dana")
        XCTAssertEqual(c.lastName, "Le vi")
        XCTAssertNil(c.email)
        XCTAssertEqual(c.notes, "line 1\nline 2")
        XCTAssertEqual(c.phones, [ContactPhone(number: "050-123-4567"), ContactPhone(number: "101", label: .extensionNumber)])
        XCTAssertNil(ContactBook.validated(Contact(firstName: " ", phones: [ContactPhone(number: "--")])))
        XCTAssertNotNil(ContactBook.validated(Contact(company: "Acme")))
        let many = Contact(firstName: "Many", phones: (0..<30).map { ContactPhone(number: "05000000\($0 + 10)") })
        XCTAssertEqual(ContactBook.validated(many)?.phones.count, ContactBook.maxPhones)
    }

    func testFileRoundTripAndLenientDecode() throws {
        let list = [contact("Dana", last: "Levi", favorite: true, phones: ["0501234567"])]
        XCTAssertEqual(try ContactBook.decode(ContactBook.encode(list)), list)
        let id = UUID()
        let json = """
            [{"id":"\(id.uuidString)","firstName":"Dana","phones":[{"number":"0501234567","label":"Pager"},{"label":"Work"},5]},
             {"id":"\(id.uuidString)","firstName":"Duplicate id"},
             {"firstName":7}, "text", {"company":"Acme","isFavorite":"yes"}]
            """
        let read = try ContactBook.decode(Data(json.utf8))
        XCTAssertEqual(read.map(\.displayName), ["Dana", "Acme"])
        XCTAssertEqual(read[0].phones, [ContactPhone(number: "0501234567", label: .other)])   // unknown label -> Other
        XCTAssertFalse(read[1].isFavorite)
        XCTAssertThrowsError(try ContactBook.decode(Data("{}".utf8)))
    }
}
