import Foundation

// Local contacts (contacts.json), the Mac counterpart of windows/src/IVRTOP.Dialer.Domain/Contacts.cs and the lookup / search
// rules of windows/src/IVRTOP.Dialer.Infrastructure/Data/ContactsRepository.cs. Phone numbers and names are not secrets.

public enum PhoneLabel: String, Codable, CaseIterable, Sendable {
    case mobile = "Mobile", work = "Work", home = "Home", extensionNumber = "Extension", fax = "Fax", other = "Other"
}

public struct ContactPhone: Codable, Equatable, Hashable, Sendable {
    public var number: String
    public var label: PhoneLabel

    public init(number: String, label: PhoneLabel = .mobile) {
        self.number = number
        self.label = label
    }

    private enum CodingKeys: String, CodingKey { case number, label }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        number = try c.decode(String.self, forKey: .number)
        label = ((try? c.decodeIfPresent(String.self, forKey: .label)) ?? nil).flatMap(PhoneLabel.init(rawValue:)) ?? .other
    }

    /// Digits-only form for caller-ID matching (PhoneNumberNormalizer.toMatchKey).
    public var matchKey: String { PhoneNumberNormalizer.toMatchKey(number) }
}

public struct Contact: Codable, Equatable, Identifiable, Sendable {
    public var id: UUID
    public var firstName: String
    public var lastName: String
    public var company: String?
    public var email: String?
    public var notes: String?
    public var isFavorite: Bool
    public var phones: [ContactPhone]
    public var updatedAt: Date
    /// File name of the stored photo (ContactPhotoRules.isStoredFileName), not a path. Nil: initials.
    public var photo: String?

    public init(id: UUID = UUID(), firstName: String = "", lastName: String = "", company: String? = nil, email: String? = nil,
                notes: String? = nil, isFavorite: Bool = false, phones: [ContactPhone] = [], updatedAt: Date = Date(),
                photo: String? = nil) {
        self.id = id
        self.firstName = firstName
        self.lastName = lastName
        self.company = company
        self.email = email
        self.notes = notes
        self.isFavorite = isFavorite
        self.phones = phones
        self.updatedAt = updatedAt
        self.photo = photo
    }

    private enum CodingKeys: String, CodingKey {
        case id, firstName, lastName, company, email, notes, isFavorite, phones, updatedAt, photo
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        func value<T: Decodable>(_ type: T.Type, _ key: CodingKeys) -> T? {
            (try? c.decodeIfPresent(type, forKey: key)) ?? nil
        }
        self.init(id: value(UUID.self, .id) ?? UUID(), firstName: value(String.self, .firstName) ?? "",
                  lastName: value(String.self, .lastName) ?? "", company: value(String.self, .company),
                  email: value(String.self, .email), notes: value(String.self, .notes),
                  isFavorite: value(Bool.self, .isFavorite) ?? false,
                  phones: (value([LossyItem<ContactPhone>].self, .phones) ?? []).compactMap(\.value),
                  updatedAt: value(Date.self, .updatedAt) ?? Date(),
                  photo: value(String.self, .photo).flatMap { ContactPhotoRules.isStoredFileName($0) ? $0 : nil })
    }

    /// "First Last" (the parts that are there).
    public var fullName: String {
        [firstName, lastName].map(\.trimmed).filter { !$0.isEmpty }.joined(separator: " ")
    }

    /// The name to show: the full name, else the company, else the first number (as Windows).
    public var displayName: String {
        if !fullName.isEmpty { return fullName }
        if let c = company?.trimmed, !c.isEmpty { return c }
        return phones.first?.number ?? ""
    }

    /// One or two letters for the avatar.
    public var initials: String {
        let parts = displayName.split(separator: " ", omittingEmptySubsequences: true)
        switch parts.count {
        case 0: return "?"
        case 1: return String(parts[0].prefix(1))
        default: return String(parts[0].prefix(1)) + String(parts[parts.count - 1].prefix(1))
        }
    }

    public func has(number: String) -> Bool {
        let key = PhoneNumberNormalizer.toMatchKey(number)
        return !key.isEmpty && phones.contains { $0.matchKey == key }
    }
}

/// Caller-ID lookup table for a contact list: the same answers as ContactBook.find, without scanning the list each time
/// (the history list looks up every row).
public struct ContactIndex {
    private let contacts: [Contact]
    private var byKey: [String: Int] = [:]    // match key -> first contact with it
    private var byTail: [String: Int] = [:]   // last 9 digits of a key of 9+ characters -> first contact with it

    public init(_ contacts: [Contact] = []) {
        self.contacts = contacts
        for (i, c) in contacts.enumerated() {
            for p in c.phones {
                let k = p.matchKey
                guard !k.isEmpty else { continue }
                if byKey[k] == nil { byKey[k] = i }
                if k.count >= 9, byTail[String(k.suffix(9))] == nil { byTail[String(k.suffix(9))] = i }
            }
        }
    }

    public func find(_ number: String) -> Contact? {
        let key = PhoneNumberNormalizer.toMatchKey(number)
        guard !key.isEmpty else { return nil }
        if let i = byKey[key] { return contacts[i] }
        guard key.count >= 9, let i = byTail[String(key.suffix(9))] else { return nil }
        return contacts[i]
    }
}

/// Contact list rules, shared by the app and the tests.
public enum ContactBook {
    public static let maxContacts = 5000
    public static let maxPhones = 20
    /// macOS Contacts read for caller ID, at most (a larger address book is read up to here).
    public static let maxSystemContacts = 20000
    static let maxField = 256
    static let maxNotes = 4000

    /// Caller-ID lookup (FindByNumberAsync): the same match key, else the same last 9 digits (+972 / 0 / prefix variations).
    /// The first contact in the list wins when two have the same number.
    public static func find(_ number: String, in contacts: [Contact]) -> Contact? {
        let key = PhoneNumberNormalizer.toMatchKey(number)
        guard !key.isEmpty else { return nil }
        if let c = contacts.first(where: { $0.phones.contains { $0.matchKey == key } }) { return c }
        guard key.count >= 9 else { return nil }
        let tail = key.suffix(9)
        return contacts.first { $0.phones.contains { p in let k = p.matchKey; return k.count >= 9 && k.hasSuffix(tail) } }
    }

    /// A contact from macOS Contacts (caller ID only, never saved): the same checks as an imported contact (control
    /// characters, lengths, numbers that cannot be matched, duplicates). nil without a usable number, since only numbers
    /// are looked up.
    public static func fromSystem(givenName: String, familyName: String, organization: String, numbers: [String]) -> Contact? {
        let c = Contact(firstName: givenName, lastName: familyName, company: organization.isBlank ? nil : organization,
                        phones: numbers.prefix(maxPhones * 2).map { ContactPhone(number: $0, label: .other) })
        guard let v = validated(c), !v.phones.isEmpty else { return nil }
        return v
    }

    /// Search by name, company, email or (2+ digits) number, like SearchAsync.
    public static func search(_ query: String, in contacts: [Contact]) -> [Contact] {
        let q = query.trimmed
        guard !q.isEmpty else { return contacts }
        let digits = PhoneNumberNormalizer.toMatchKey(q)
        return contacts.filter { c in
            c.fullName.localizedCaseInsensitiveContains(q)
                || (c.company?.localizedCaseInsensitiveContains(q) ?? false)
                || (c.email?.localizedCaseInsensitiveContains(q) ?? false)
                || (digits.count >= 2 && c.phones.contains { $0.matchKey.contains(digits) })
        }
    }

    /// Favourites first, then by name (the user's language rules).
    public static func sorted(_ contacts: [Contact]) -> [Contact] {
        contacts.sorted { a, b in
            if a.isFavorite != b.isFavorite { return a.isFavorite }
            return a.displayName.localizedStandardCompare(b.displayName) == .orderedAscending
        }
    }

    /// Cleans a contact before saving (trimmed fields, no empty or invalid numbers). Nil when nothing is left to save:
    /// a contact needs a name, a company or at least one number.
    public static func validated(_ contact: Contact) -> Contact? {
        var c = contact
        func clean(_ s: String?, max: Int = maxField) -> String? {
            guard let t = s?.trimmed, !t.isEmpty, t.dotNetLength <= max,
                  !t.unicodeScalars.contains(where: { $0.isControl && $0 != "\n" && $0 != "\t" }) else { return nil }
            return t
        }
        c.firstName = clean(c.firstName).map { $0.replacingOccurrences(of: "\n", with: " ") } ?? ""
        c.lastName = clean(c.lastName).map { $0.replacingOccurrences(of: "\n", with: " ") } ?? ""
        c.company = clean(c.company)?.replacingOccurrences(of: "\n", with: " ")
        c.email = clean(c.email).flatMap { $0.contains("\n") || $0.contains(" ") ? nil : $0 }
        c.notes = clean(c.notes, max: maxNotes)
        var seen = Set<String>()
        c.phones = Array(c.phones.compactMap { p -> ContactPhone? in
            guard let n = clean(p.number, max: 64), !n.contains("\n") else { return nil }
            let key = PhoneNumberNormalizer.toMatchKey(n)
            guard !key.isEmpty, seen.insert(key).inserted else { return nil }
            return ContactPhone(number: n, label: p.label)
        }.prefix(maxPhones))
        if !ContactPhotoRules.isStoredFileName(c.photo) { c.photo = nil }
        if c.fullName.isEmpty && (c.company ?? "").isEmpty && c.phones.isEmpty { return nil }
        return c
    }

    /// The contacts of an imported file to add to the list: each one validated and given a new id, without the ones already
    /// there (one of its numbers is saved, matched as caller ID is: the same key or the same last 9 digits; or, for a
    /// contact without numbers, a contact of the same name), up to maxContacts.
    public static func importable(_ imported: [Contact], existing: [Contact], now: Date = Date()) -> [Contact] {
        var keys = Set<String>(), tails = Set<String>()
        func add(_ k: String) {
            keys.insert(k)
            if k.count >= 9 { tails.insert(String(k.suffix(9))) }
        }
        func known(_ k: String) -> Bool { keys.contains(k) || (k.count >= 9 && tails.contains(String(k.suffix(9)))) }
        existing.flatMap(\.phones).map(\.matchKey).filter { !$0.isEmpty }.forEach(add)
        var names = Set(existing.filter { $0.phones.isEmpty }.map { $0.displayName.lowercased() })
        var out: [Contact] = []
        for raw in imported {
            guard existing.count + out.count < maxContacts else { break }
            guard var c = validated(raw) else { continue }
            let k = c.phones.map(\.matchKey)
            if k.isEmpty {
                guard names.insert(c.displayName.lowercased()).inserted else { continue }
            } else {
                guard !k.contains(where: known) else { continue }
                k.forEach(add)
            }
            c.id = UUID()
            c.updatedAt = now
            c.photo = nil   // an imported contact never points at a stored photo
            out.append(c)
        }
        return out
    }

    // MARK: - file (contacts.json)

    public static func encode(_ list: [Contact]) throws -> Data {
        let e = JSONEncoder()
        e.outputFormatting = [.sortedKeys]
        return try e.encode(list)
    }

    /// Reads the contacts file leniently: a contact that does not decode or validate is dropped, not the whole file.
    /// Throws only when the file is not a JSON array at all.
    public static func decode(_ data: Data) throws -> [Contact] {
        let items = try JSONDecoder().decode([LossyItem<Contact>].self, from: data)
        var ids = Set<UUID>()
        return Array(items.compactMap { $0.value.flatMap(validated) }.filter { ids.insert($0.id).inserted }.prefix(maxContacts))
    }
}
