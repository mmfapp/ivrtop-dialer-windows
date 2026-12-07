import Foundation

// Contact import / export (CSV and vCard) and the call history CSV: a port of
// windows/src/IVRTOP.Dialer.Infrastructure/Interchange/ContactInterchange.cs. Both apps run contracts/test-vectors/interchange.json,
// so a file written by one app reads the same in the other.
//
// The text is handled as Unicode scalars, never as Swift Characters: "\r\n" is one Character in Swift, and the .NET code
// splits, trims and replaces per UTF-16 unit. Fields the Mac does not have (job title, SIP URI, groups, tags) are written
// empty and skipped on import. The parsers return what the file holds; the app cleans each contact with ContactBook.validated.

public enum ContactInterchange {
    /// Files larger than this are refused before they are read (the app checks the size; contact files are small).
    public static let maxImportBytes = 10 * 1024 * 1024

    static let csvHeader = ["FirstName", "LastName", "Company", "JobTitle", "Email", "Mobile", "Work", "Home", "Extension",
                            "SipUri", "Groups", "Tags", "Favorite", "Notes"]
    private static let bom: [UInt8] = [0xEF, 0xBB, 0xBF]

    // MARK: - CSV

    /// RFC 4180, UTF-8 with a BOM (Excel opens Hebrew correctly), CRLF lines.
    public static func exportCsv(_ contacts: [Contact]) -> Data {
        var lines = [csvHeader.joined(separator: ",")]
        for c in contacts {
            func phones(_ l: PhoneLabel) -> String { c.phones.filter { $0.label == l }.map(\.number).joined(separator: " / ") }
            let row = [c.firstName, c.lastName, c.company ?? "", "", c.email ?? "",
                       phones(.mobile), phones(.work), phones(.home), phones(.extensionNumber),
                       "", "", "", c.isFavorite ? "1" : "0", c.notes ?? ""]
            lines.append(row.map(csvEscape).joined(separator: ","))
        }
        return Data(bom) + Data(lines.map { $0 + "\r\n" }.joined().utf8)
    }

    /// Reads a CSV with a header row. Column names are matched in English (this app's export, Outlook, Google) and Hebrew.
    public static func importCsv(_ data: Data) -> [Contact] {
        let rows = parseCsv(decodeText(data))
        guard let first = rows.first else { return [] }
        let header = first.map { netTrim($0).lowercased() }
        func col(_ names: String...) -> Int { header.firstIndex { names.contains($0) } ?? -1 }
        let fn = col("firstname", "first name", "given name", "שם פרטי"), ln = col("lastname", "last name", "family name", "שם משפחה")
        let name = col("name", "full name", "שם"), co = col("company", "organization", "חברה")
        let em = col("email", "e-mail", "e-mail address", "דוא\"ל"), mob = col("mobile", "mobile phone", "נייד")
        let work = col("work", "business phone", "phone", "טלפון"), home = col("home", "home phone"), ext = col("extension", "שלוחה")
        let fav = col("favorite"), no = col("notes", "הערות")

        var list: [Contact] = []
        for row in rows.dropFirst() {
            func get(_ i: Int) -> String { i >= 0 && i < row.count ? netTrim(row[i]) : "" }
            var c = Contact(firstName: get(fn), lastName: get(ln), company: nullIfEmpty(get(co)), email: nullIfEmpty(get(em)),
                            notes: nullIfEmpty(get(no)), isFavorite: ["1", "true", "yes"].contains(get(fav)))
            let full = get(name)
            if c.firstName.isEmpty && c.lastName.isEmpty && !full.isEmpty {
                let parts = split(full, [" "], maxParts: 2)
                c.firstName = parts[0]
                c.lastName = parts.count > 1 ? parts[1] : ""
            }
            let phoneColumns: [(Int, PhoneLabel)] = [(mob, .mobile), (work, .work), (home, .home), (ext, .extensionNumber)]
            for (column, label) in phoneColumns {
                for n in split(get(column), ["/", ";"]).map(netTrim) where !n.isEmpty {
                    c.phones.append(ContactPhone(number: n, label: label))
                }
            }
            if !windowsDisplayName(c).isEmpty { list.append(c) }
        }
        return list
    }

    // MARK: - vCard

    /// vCard 3.0, UTF-8 without a BOM, CRLF lines.
    public static func exportVcf(_ contacts: [Contact]) -> Data {
        var out = ""
        func line(_ s: String) { out += s + "\r\n" }
        for c in contacts {
            line("BEGIN:VCARD")
            line("VERSION:3.0")
            line("N:\(vEscape(c.lastName));\(vEscape(c.firstName));;;")
            line("FN:\(vEscape(windowsDisplayName(c)))")
            if let co = c.company { line("ORG:\(vEscape(co))") }
            if let em = c.email { line("EMAIL;TYPE=INTERNET:\(vEscape(em))") }
            for p in c.phones {
                let type: String
                switch p.label {
                case .mobile: type = "CELL"
                case .home: type = "HOME"
                case .fax: type = "FAX"
                default: type = "WORK"
                }
                line("TEL;TYPE=\(type):\(vEscape(p.number))")
            }
            if let n = c.notes { line("NOTE:\(vEscape(n))") }
            line("END:VCARD")
        }
        return Data(out.utf8)
    }

    /// Reads vCard 2.1 / 3.0 / 4.0 (one or many cards per file).
    public static func importVcf(_ data: Data) -> [Contact] {
        var text = decodeText(data)
        // Unfold continuation lines (RFC 6350 §3.2), in the same order as Windows.
        for fold in ["\r\n ", "\r\n\t", "\n ", "\n\t"] { text = replacing(text, fold, "") }
        var list: [Contact] = []
        var cur: Contact?
        for raw in split(text, ["\n"]) {
            let line = trimEnd(raw, "\r")
            let upper = line.uppercased()
            if upper == "BEGIN:VCARD" { cur = Contact(); continue }
            if upper == "END:VCARD" {
                if let c = cur, !windowsDisplayName(c).isEmpty { list.append(c) }
                cur = nil
                continue
            }
            guard var c = cur else { continue }
            let scalars = Array(line.unicodeScalars)
            guard let colon = scalars.firstIndex(of: ":"), colon > 0 else { continue }
            let key = string(scalars[..<colon]).uppercased()
            let value = vUnescape(string(scalars[(colon + 1)...]))
            switch split(key, [";"])[0] {
            case "N":
                let n = split(value, [";"])
                c.lastName = n[0]
                c.firstName = n.count > 1 ? n[1] : ""
            case "FN" where c.firstName.isEmpty && c.lastName.isEmpty:
                let parts = split(value, [" "], maxParts: 2)
                c.firstName = parts[0]
                c.lastName = parts.count > 1 ? parts[1] : ""
            case "ORG": c.company = split(value, [";"])[0]
            case "EMAIL": if c.email == nil { c.email = value }
            case "NOTE": c.notes = value
            case "TEL":
                let label: PhoneLabel = key.contains("CELL") ? .mobile : key.contains("HOME") ? .home : key.contains("FAX") ? .fax : .work
                c.phones.append(ContactPhone(number: replacing(value, "tel:", "", ignoreAsciiCase: true), label: label))
            default: break
            }
            cur = c
        }
        return list
    }

    // MARK: - call history

    /// The history as CSV, in the Windows column order (EndReason is empty: the Mac does not keep one).
    public static func exportHistoryCsv(_ records: [CallRecord], accountName: (UUID) -> String, timeZone: TimeZone = .current) -> Data {
        func formatter(_ format: String) -> DateFormatter {
            let f = DateFormatter()
            f.locale = Locale(identifier: "en_US_POSIX")
            f.calendar = Calendar(identifier: .gregorian)
            f.timeZone = timeZone
            f.dateFormat = format
            return f
        }
        let day = formatter("dd/MM/yyyy"), time = formatter("HH:mm:ss")
        var lines = ["Date,Time,Direction,Outcome,Number,Name,DurationSeconds,Account,SipStatus,EndReason"]
        for r in records {
            let row = [day.string(from: r.startedAt), time.string(from: r.startedAt), r.direction.rawValue, r.outcome.rawValue,
                       r.remoteNumber, r.remoteDisplayName ?? "", String(Int(r.duration)), accountName(r.accountId),
                       String(r.sipStatus), ""]
            lines.append(row.map(csvEscape).joined(separator: ","))
        }
        return Data(bom) + Data(lines.map { $0 + "\r\n" }.joined().utf8)
    }

    // MARK: - helpers

    /// One CSV field. Spreadsheet formulas (=, @, tab, CR, and + / - not followed by a plain number) get a leading
    /// apostrophe so Excel shows them as text; phone numbers such as +972... stay as they are.
    static func csvEscape(_ value: String) -> String {
        var s = Array(value.unicodeScalars)
        if let f = s.first {
            let formula = f == "=" || f == "@" || f == "\t" || f == "\r"
            let sign = s.count > 1 && (f == "-" || f == "+") && !s.dropFirst().allSatisfy { isNetDigit($0) || $0 == " " || $0 == "-" }
            if formula || sign { s.insert("'", at: 0) }
        }
        guard s.contains(where: { $0 == "," || $0 == "\"" || $0 == "\n" || $0 == "\r" }) else { return string(s) }
        var out: [Unicode.Scalar] = ["\""]
        for ch in s {
            out.append(ch)
            if ch == "\"" { out.append("\"") }
        }
        out.append("\"")
        return string(out)
    }

    /// RFC 4180 rows (quoted fields, "" inside quotes, CRLF / LF / CR line ends). Rows whose fields are all empty are skipped.
    static func parseCsv(_ text: String) -> [[String]] {
        let s = Array(text.unicodeScalars)
        var rows: [[String]] = []
        var row: [String] = []
        var field: [Unicode.Scalar] = []
        var inQuotes = false
        func endRow() {
            row.append(string(field))
            field.removeAll()
            if row.contains(where: { !$0.isEmpty }) { rows.append(row) }
            row.removeAll()
        }
        var i = 0
        while i < s.count {
            let ch = s[i]
            if inQuotes {
                if ch == "\"" && i + 1 < s.count && s[i + 1] == "\"" { field.append("\""); i += 1 }
                else if ch == "\"" { inQuotes = false }
                else { field.append(ch) }
            } else if ch == "\"" {
                inQuotes = true
            } else if ch == "," {
                row.append(string(field))
                field.removeAll()
            } else if ch == "\n" || ch == "\r" {
                if ch == "\r" && i + 1 < s.count && s[i + 1] == "\n" { i += 1 }
                endRow()
            } else {
                field.append(ch)
            }
            i += 1
        }
        endRow()
        return rows
    }

    /// File bytes to text as .NET's StreamReader reads them: a UTF-8 / UTF-16 / UTF-32 BOM picks the encoding, else UTF-8
    /// (invalid bytes become U+FFFD).
    static func decodeText(_ data: Data) -> String {
        let b = [UInt8](data.prefix(4))
        if b.starts(with: bom) { return String(decoding: data.dropFirst(3), as: UTF8.self) }
        if b.starts(with: [0xFF, 0xFE, 0, 0]) { return String(data: Data(data.dropFirst(4)), encoding: .utf32LittleEndian) ?? "" }
        if b.starts(with: [0xFF, 0xFE]) { return String(data: Data(data.dropFirst(2)), encoding: .utf16LittleEndian) ?? "" }
        if b.starts(with: [0xFE, 0xFF]) { return String(data: Data(data.dropFirst(2)), encoding: .utf16BigEndian) ?? "" }
        return String(decoding: data, as: UTF8.self)
    }

    /// Contact.DisplayName of the Windows app, which decides whether an imported row is kept: the name, else the company
    /// (even an empty one), else the first number.
    static func windowsDisplayName(_ c: Contact) -> String {
        let full = [c.firstName, c.lastName].filter { $0.unicodeScalars.contains { !$0.properties.isWhitespace } }.joined(separator: " ")
        if !full.isEmpty { return full }
        return c.company ?? c.phones.first?.number ?? ""
    }

    private static func vEscape(_ s: String) -> String {
        var t = replacing(s, "\\", "\\\\")
        t = replacing(t, ",", "\\,")
        t = replacing(t, ";", "\\;")
        return replacing(t, "\n", "\\n")
    }

    private static func vUnescape(_ s: String) -> String {
        var t = replacing(s, "\\n", "\n")
        t = replacing(t, "\\N", "\n")
        t = replacing(t, "\\,", ",")
        t = replacing(t, "\\;", ";")
        return replacing(t, "\\\\", "\\")
    }

    private static func nullIfEmpty(_ s: String) -> String? { s.isEmpty ? nil : s }

    /// char.IsDigit: a decimal digit of the Basic Multilingual Plane (.NET looks at UTF-16 units).
    private static func isNetDigit(_ u: Unicode.Scalar) -> Bool { u.value <= 0xFFFF && u.properties.numericType == .decimal }

    private static func string<S: Sequence>(_ scalars: S) -> String where S.Element == Unicode.Scalar {
        var v = String.UnicodeScalarView()
        v.append(contentsOf: scalars)
        return String(v)
    }

    /// string.Trim(): white space at both ends.
    static func netTrim(_ s: String) -> String {
        let u = Array(s.unicodeScalars)
        guard let start = u.firstIndex(where: { !$0.properties.isWhitespace }),
              let end = u.lastIndex(where: { !$0.properties.isWhitespace }) else { return "" }
        return string(u[start...end])
    }

    private static func trimEnd(_ s: String, _ ch: Unicode.Scalar) -> String {
        var u = Array(s.unicodeScalars)
        while u.last == ch { u.removeLast() }
        return string(u)
    }

    /// string.Split(separators, maxParts): empty parts are kept; the last part holds the rest of the text.
    static func split(_ s: String, _ separators: Set<Unicode.Scalar>, maxParts: Int = .max) -> [String] {
        var parts: [String] = []
        var cur: [Unicode.Scalar] = []
        for ch in s.unicodeScalars {
            if separators.contains(ch) && parts.count + 1 < maxParts {
                parts.append(string(cur))
                cur.removeAll()
            } else {
                cur.append(ch)
            }
        }
        parts.append(string(cur))
        return parts
    }

    /// string.Replace (ordinal; or OrdinalIgnoreCase for an ASCII pattern): every match, left to right, no overlaps.
    static func replacing(_ s: String, _ old: String, _ new: String, ignoreAsciiCase: Bool = false) -> String {
        let text = Array(s.unicodeScalars), pattern = Array(old.unicodeScalars), with = Array(new.unicodeScalars)
        guard !pattern.isEmpty, text.count >= pattern.count else { return s }
        func fold(_ u: Unicode.Scalar) -> UInt32 {
            ignoreAsciiCase && u.value >= 0x41 && u.value <= 0x5A ? u.value + 0x20 : u.value
        }
        var out: [Unicode.Scalar] = []
        out.reserveCapacity(text.count)
        var i = 0
        while i < text.count {
            if i + pattern.count <= text.count && zip(text[i..<(i + pattern.count)], pattern).allSatisfy({ fold($0) == fold($1) }) {
                out.append(contentsOf: with)
                i += pattern.count
            } else {
                out.append(text[i])
                i += 1
            }
        }
        return string(out)
    }
}
