import Foundation

/// T9 name search on the dial pad, a port of windows/src/IVRTOP.Dialer.Core/Phone/T9.cs (Israeli keypad layout):
/// 2: ABC דהו · 3: DEF אבג · 4: GHI מנ · 5: JKL יכל · 6: MNO זחט · 7: PQRS רשת · 8: TUV צק · 9: WXYZ סעפ · 0: +.
/// Final forms (ך ם ן ף ץ) map like their regular letters. Checked by contracts/test-vectors/t9.json on both apps.
public enum T9 {
    /// The letters printed under each key of the dial pad.
    public static let keyLetters: [Character: (latin: String, hebrew: String)] = [
        "1": ("", ""), "2": ("ABC", "דהו"), "3": ("DEF", "אבג"), "4": ("GHI", "מנ"), "5": ("JKL", "יכל"),
        "6": ("MNO", "זחט"), "7": ("PQRS", "רשת"), "8": ("TUV", "צק"), "9": ("WXYZ", "סעפ"), "0": ("+", ""),
    ]

    private static let map: [Unicode.Scalar: Unicode.Scalar] = {
        var d: [Unicode.Scalar: Unicode.Scalar] = [:]
        for (key, letters) in keyLetters {
            guard let k = key.unicodeScalars.first else { continue }
            for u in letters.latin.unicodeScalars {
                d[u] = k
                for l in String(u).lowercased().unicodeScalars { d[l] = k }
            }
            for u in letters.hebrew.unicodeScalars { d[u] = k }
        }
        d["ך"] = "5"; d["ם"] = "4"; d["ן"] = "4"; d["ף"] = "9"; d["ץ"] = "8"
        for u in "0123456789".unicodeScalars { d[u] = u }
        return d
    }()

    /// A name as T9 digits. Words (split by white space, - ' " .) are separated by one space; other characters are dropped.
    public static func encode(_ text: String) -> String {
        var out = String.UnicodeScalarView()
        for u in text.unicodeScalars {
            if let d = map[u] {
                out.append(d)
            } else if u.properties.isWhitespace || u == "-" || u == "'" || u == "\"" || u == "." {
                if let last = out.last, last != " " { out.append(" ") }
            }
        }
        while out.last == " " { out.removeLast() }
        return String(out)
    }

    /// True when the digits start the whole encoded name, or one of its words.
    public static func matches(_ encodedName: String, _ digits: String) -> Bool {
        guard !digits.isEmpty else { return false }
        if encodedName.replacingOccurrences(of: " ", with: "").hasPrefix(digits) { return true }
        return encodedName.split(separator: " ").contains { $0.hasPrefix(digits) }
    }
}

/// One line under the dialer's number field: a contact found by T9 / number, or a recent call.
public struct DialSuggestion: Equatable, Identifiable, Sendable {
    public let id: Int
    public let name: String
    public let number: String
    /// The formatted number for a contact; nil for a recent call (the app shows "From recent calls").
    public let detail: String?
    public let contactId: UUID?

    public var isFromHistory: Bool { detail == nil }
}

/// The dialer's suggestions, as the Windows DialerViewModel builds them: contacts whose name matches the digits by T9 or
/// whose number contains them (favourites first), then recent calls with the digits that are not already listed.
public enum DialSuggestions {
    public static let maxShown = 8
    static let maxRecent = 6

    public static func build(_ input: String, contacts: [Contact], history: [CallRecord]) -> [DialSuggestion] {
        let digits = String(input.unicodeScalars.filter { $0.value >= 0x30 && $0.value <= 0x39 }.map(Character.init))
        guard digits.count >= 2 else { return [] }

        var list: [DialSuggestion] = []
        func add(_ name: String, _ number: String, _ detail: String?, _ contactId: UUID?) {
            list.append(DialSuggestion(id: list.count, name: name, number: number, detail: detail, contactId: contactId))
        }
        let found = ContactBook.sorted(contacts).filter { c in
            T9.matches(T9.encode(c.displayName), digits) || c.phones.contains { $0.matchKey.contains(digits) }
        }
        for c in found.prefix(maxShown) {
            guard let phone = c.phones.first(where: { $0.matchKey.contains(digits) }) ?? c.phones.first else { continue }
            add(c.displayName, phone.number, PhoneNumberNormalizer.formatForDisplay(phone.number), c.id)
        }

        var seenNumbers = Set<String>()
        for r in CallHistory.filter(history, .all, search: digits).prefix(maxRecent) where seenNumbers.insert(r.remoteNumber).inserted {
            let key = PhoneNumberNormalizer.toMatchKey(r.remoteNumber)
            if list.contains(where: { PhoneNumberNormalizer.toMatchKey($0.number) == key }) { continue }
            let name = r.remoteDisplayName.flatMap { $0.isBlank ? nil : $0 } ?? PhoneNumberNormalizer.formatForDisplay(r.remoteNumber)
            add(name, r.remoteNumber, nil, nil)
        }
        return Array(list.prefix(maxShown))
    }
}
