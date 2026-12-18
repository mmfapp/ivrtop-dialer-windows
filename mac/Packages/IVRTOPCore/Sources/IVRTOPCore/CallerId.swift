import Foundation

/// The outgoing caller ID the user picks from the account's allowed list (Windows: CallerIdRules in Core/Phone; shared
/// cases in contracts/test-vectors/caller-id.json). It travels as a P-Preferred-Identity header (<sip:NUMBER@domain>);
/// the PBX uses it only when it trusts the endpoint (Asterisk: trust_id_inbound=yes) and may still refuse a number it
/// does not own. The engine accepts only this shape (ivrtop_sip.h).
public enum CallerIdRules {
    public static let maxNumbers = 20
    public static let headerName = "P-Preferred-Identity"

    /// "03-555 1234" → "035551234", "+972 3 555 1234" → "+97235551234"; nil if it is not a phone number.
    public static func normalize(_ input: String?) -> String? {
        guard let input else { return nil }
        let removed = Set<Unicode.Scalar>([" ", "-", "(", ")", "."])
        let scalars = input.trimmingCharacters(in: .whitespacesAndNewlines).unicodeScalars.filter { !removed.contains($0) }
        let s = String(String.UnicodeScalarView(scalars))
        let digits = s.hasPrefix("+") ? s.dropFirst() : Substring(s)
        guard (2...20).contains(digits.count), digits.unicodeScalars.allSatisfy({ $0.value >= 48 && $0.value <= 57 }) else {
            return nil
        }
        return s
    }

    /// The editor's text (comma, semicolon or one per line) → distinct normalized numbers, at most `maxNumbers`, and the
    /// entries that are not phone numbers.
    public static func parseList(_ text: String) -> (numbers: [String], invalid: [String]) {
        var numbers: [String] = []
        var invalid: [String] = []
        for raw in text.components(separatedBy: CharacterSet(charactersIn: ",;\n\r")) {
            let part = raw.trimmingCharacters(in: .whitespaces)
            if part.isEmpty { continue }
            guard let n = normalize(part) else { invalid.append(part); continue }
            if !numbers.contains(n) && numbers.count < maxNumbers { numbers.append(n) }
        }
        return (numbers, invalid)
    }

    /// The account's allowed numbers, cleaned (the stored file may be edited by hand).
    public static func allowed(_ account: SipAccount) -> [String] {
        var result: [String] = []
        for n in (account.allowedCallerIds ?? []).compactMap(normalize) where !result.contains(n) && result.count < maxNumbers {
            result.append(n)
        }
        return result
    }

    /// The header value for a call from `account`, or nil to leave the caller ID to the PBX: nothing chosen, the choice
    /// is no longer allowed, or the domain is not a plain host name.
    public static func preferredIdentity(_ account: SipAccount) -> String? {
        guard let n = normalize(account.outgoingCallerId), allowed(account).contains(n) else { return nil }
        let domain = account.domain.trimmingCharacters(in: .whitespaces)
        return isPlainDomain(domain) ? "<sip:\(n)@\(domain)>" : nil
    }

    /// host[:port]: letters, digits, '.' and '-' (1-253), then an optional port of 1-5 digits.
    private static func isPlainDomain(_ d: String) -> Bool {
        let parts = d.split(separator: ":", omittingEmptySubsequences: false)
        guard parts.count <= 2, let host = parts.first, (1...253).contains(host.count),
              host.unicodeScalars.allSatisfy({ CharacterSet.alphanumerics.contains($0) && $0.isASCII || $0 == "." || $0 == "-" })
        else { return false }
        if parts.count == 2 {
            let port = parts[1]
            return (1...5).contains(port.count) && port.unicodeScalars.allSatisfy { $0.value >= 48 && $0.value <= 57 }
        }
        return true
    }
}
