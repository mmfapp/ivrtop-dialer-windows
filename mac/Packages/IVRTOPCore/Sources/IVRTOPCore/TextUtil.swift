import Foundation

// Small string helpers that reproduce the .NET behaviour the Windows parsers rely on, so both apps read links alike.

extension StringProtocol {
    /// .NET string.IsNullOrWhiteSpace (for a non-nil string).
    var isBlank: Bool { unicodeScalars.allSatisfy { $0.properties.isWhitespace } }

    /// .NET string.Trim(): Unicode white space at both ends.
    var trimmed: String { String(self).trimmingCharacters(in: .whitespacesAndNewlines) }

    /// Length in UTF-16 code units, like .NET string.Length (the limits in the parsers are .NET lengths).
    var dotNetLength: Int { utf16.count }

    func hasPrefixIgnoringCase(_ prefix: String) -> Bool {
        guard count >= prefix.count else { return false }
        return self.prefix(prefix.count).lowercased() == prefix.lowercased()
    }
}

extension Unicode.Scalar {
    var isControl: Bool { properties.generalCategory == .control }
}

enum PercentDecoding {
    /// Decodes %XX sequences (UTF-8); invalid sequences stay as they are, like HttpUtility.UrlDecode / Uri.UnescapeDataString.
    /// plusAsSpace: query-string rules ("+" is a space), as HttpUtility.ParseQueryString does.
    static func decode<S: StringProtocol>(_ s: S, plusAsSpace: Bool) -> String {
        let u = Array(s.utf8)
        var out: [UInt8] = []
        out.reserveCapacity(u.count)
        var i = 0
        while i < u.count {
            let b = u[i]
            if plusAsSpace && b == UInt8(ascii: "+") {
                out.append(0x20); i += 1; continue
            }
            if b == UInt8(ascii: "%"), i + 2 < u.count, let h = hex(u[i + 1]), let l = hex(u[i + 2]) {
                out.append(h << 4 | l); i += 3; continue
            }
            out.append(b); i += 1
        }
        return String(decoding: out, as: UTF8.self)
    }

    private static func hex(_ c: UInt8) -> UInt8? {
        switch c {
        case UInt8(ascii: "0")...UInt8(ascii: "9"): return c - UInt8(ascii: "0")
        case UInt8(ascii: "a")...UInt8(ascii: "f"): return c - UInt8(ascii: "a") + 10
        case UInt8(ascii: "A")...UInt8(ascii: "F"): return c - UInt8(ascii: "A") + 10
        default: return nil
        }
    }
}

enum QueryString {
    /// HttpUtility.ParseQueryString semantics: "&"-separated, keys case-insensitive (stored lowercased), "+" = space,
    /// a segment without "=" is ignored, a repeated key joins its values with ",".
    static func parse<S: StringProtocol>(_ query: S) -> [String: String] {
        var d: [String: String] = [:]
        for segment in query.split(separator: "&", omittingEmptySubsequences: true) {
            guard let eq = segment.firstIndex(of: "=") else { continue }
            let key = PercentDecoding.decode(segment[..<eq], plusAsSpace: true).lowercased()
            let value = PercentDecoding.decode(segment[segment.index(after: eq)...], plusAsSpace: true)
            if let old = d[key] { d[key] = old + "," + value } else { d[key] = value }
        }
        return d
    }
}

/// Splits a URI into the parts the parsers need, without URL/URLComponents normalisation (which differs between
/// macOS versions). Close to .NET System.Uri for the link shapes the app accepts.
struct SimpleURI {
    let scheme: String   // lowercased
    let host: String     // lowercased, without user info and port; "" when there is no authority
    let path: String     // as written (percent-encoded)
    let query: String    // without "?"
    let fragment: String // without "#"

    init?(_ text: String) {
        guard let colon = text.firstIndex(of: ":") else { return nil }
        let scheme = text[..<colon]
        guard let first = scheme.unicodeScalars.first, first.isASCII, CharacterSet.letters.contains(first),
              scheme.unicodeScalars.allSatisfy({ $0.isASCII && (CharacterSet.alphanumerics.contains($0) || "+-.".unicodeScalars.contains($0)) })
        else { return nil }
        var rest = text[text.index(after: colon)...]
        var fragment = Substring("")
        if let hash = rest.firstIndex(of: "#") {
            fragment = rest[rest.index(after: hash)...]
            rest = rest[..<hash]
        }
        var query = Substring("")
        if let q = rest.firstIndex(of: "?") {
            query = rest[rest.index(after: q)...]
            rest = rest[..<q]
        }
        var host = Substring("")
        if rest.hasPrefix("//") {
            rest = rest.dropFirst(2)
            let end = rest.firstIndex(of: "/") ?? rest.endIndex
            var authority = rest[..<end]
            rest = rest[end...]
            if let at = authority.lastIndex(of: "@") { authority = authority[authority.index(after: at)...] }
            if authority.hasPrefix("[") {
                if let close = authority.firstIndex(of: "]") { authority = authority[...close] }
            } else if let c = authority.firstIndex(of: ":") {
                authority = authority[..<c]
            }
            host = authority
        }
        self.scheme = scheme.lowercased()
        self.host = host.lowercased()
        self.path = String(rest)
        self.query = String(query)
        self.fragment = String(fragment)
    }
}
