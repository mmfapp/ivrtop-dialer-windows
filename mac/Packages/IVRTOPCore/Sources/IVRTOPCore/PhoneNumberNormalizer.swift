import Foundation

public enum DialTargetKind: String, Sendable {
    case empty = "Empty", phoneNumber = "PhoneNumber", extensionNumber = "Extension", featureCode = "FeatureCode",
         sipUri = "SipUri", invalid = "Invalid"
}

public struct DialTarget: Equatable, Sendable {
    public let kind: DialTargetKind
    public let value: String
    public let display: String
}

/// Normalizes user-entered / pasted / link-provided numbers. Port of windows/src/IVRTOP.Dialer.Core/Phone/PhoneNumberNormalizer.cs;
/// both run contracts/test-vectors/phone-numbers.json.
///  - Strip formatting: spaces, dashes, dots, parentheses, NBSP, and Unicode bidi marks (Hebrew text often carries them when copied).
///  - Convert non-ASCII digits (Arabic-Indic, full-width) to ASCII.
///  - Keep "*", "#", a leading "+", and "," / ";" pauses so PBX feature codes (*72, #31#) and extensions stay intact.
///  - Never alter SIP URIs other than trimming / scheme normalization; strip URI headers (no header injection from links).
public enum PhoneNumberNormalizer {
    static let maxLength = 64

    public static func parse(_ raw: String?) -> DialTarget {
        guard let raw, !raw.isBlank else { return DialTarget(kind: .empty, value: "", display: "") }
        var input = stripInvisible(raw).trimmed

        // tel:/callto: prefixes (from links or pasted URIs)
        if input.hasPrefixIgnoringCase("tel:") {
            input = PercentDecoding.decode(input.dropFirst(4), plusAsSpace: false)
        } else if input.hasPrefixIgnoringCase("callto:") {
            input = PercentDecoding.decode(input.dropFirst(7).drop(while: { $0 == "/" }), plusAsSpace: false)
        }

        if input.hasPrefixIgnoringCase("sip:") || input.hasPrefixIgnoringCase("sips:") || input.contains("@") {
            return parseSipUri(input)
        }

        // RFC 3966 parameters (tel:+972...;ext=12): keep ext as a DTMF pause sequence
        var ext: String?
        if let r = input.range(of: ";ext=", options: .caseInsensitive) {
            ext = cleanDigits(input[r.upperBound...], allowPlus: false)
            input = String(input[..<r.lowerBound])
        } else if input.contains(";") && !trimEnd(input).hasSuffix(";"), let p = input.firstIndex(of: ";"),
                  p != input.startIndex, input[input.index(after: p)...].contains("=") {
            input = String(input[..<p])
        }

        var cleaned = cleanDigits(input, allowPlus: true)
        if cleaned.isEmpty || cleaned.count > maxLength { return DialTarget(kind: .invalid, value: "", display: input) }
        if let ext, !ext.isEmpty { cleaned += "," + ext }

        let kind: DialTargetKind
        if cleaned.first == "*" || cleaned.first == "#" {
            kind = .featureCode
        } else if !cleaned.hasPrefix("+") && cleaned.count <= 6 {
            kind = .extensionNumber
        } else {
            kind = .phoneNumber
        }
        return DialTarget(kind: kind, value: cleaned, display: formatForDisplay(cleaned))
    }

    /// Digits-only form used for matching (caller ID ↔ contacts, block rules, T9).
    public static func toMatchKey(_ number: String?, defaultCountryCode cc: String = "972") -> String {
        guard let number, !number.isEmpty else { return "" }
        var s = cleanDigits(stripInvisible(number), allowPlus: true)
        if let i = s.firstIndex(where: { $0 == "," || $0 == ";" }) { s = String(s[..<i]) }
        if s.hasPrefix("+" + cc) { s = "0" + String(s.dropFirst(1 + cc.count)) }
        else if s.hasPrefix("00" + cc) { s = "0" + String(s.dropFirst(2 + cc.count)) }
        else if s.hasPrefix("+") { s = "00" + String(s.dropFirst()) }
        return s
    }

    /// Applies the account dial format just before building the SIP request URI.
    public static func applyDialFormat(_ number: String, _ format: DialNumberFormat, defaultCountryCode cc: String = "972") -> String {
        if format == .asTyped || number.isEmpty || number.first == "*" || number.first == "#" { return number }
        var n = number
        var tail = ""
        if let i = n.firstIndex(where: { $0 == "," || $0 == ";" }) { tail = String(n[i...]); n = String(n[..<i]) }
        switch format {
        case .israeliLocal:
            if n.hasPrefix("+" + cc) { n = "0" + String(n.dropFirst(1 + cc.count)) }
            else if n.hasPrefix("00" + cc) { n = "0" + String(n.dropFirst(2 + cc.count)) }
        case .e164:
            if n.hasPrefix("00") { n = "+" + String(n.dropFirst(2)) }
            else if n.hasPrefix("0") && n.count >= 9 { n = "+" + cc + String(n.dropFirst()) }
        case .asTyped:
            break
        }
        return n + tail
    }

    /// Human formatting for Israeli numbers (050-123-4567, 02-123-4567). Others unchanged.
    public static func formatForDisplay(_ number: String) -> String {
        if number.isEmpty { return "" }
        var core = number
        var tail = ""
        if let i = core.firstIndex(where: { $0 == "," || $0 == ";" }) { tail = String(core[i...]); core = String(core[..<i]) }
        let c = Array(core)
        func part(_ from: Int, _ to: Int? = nil) -> String { String(c[from..<(to ?? c.count)]) }

        if c.allSatisfy({ ("0"..."9").contains($0) }) {
            if c.count == 10 && (core.hasPrefix("05") || core.hasPrefix("07")) { return "\(part(0, 3))-\(part(3, 6))-\(part(6))\(tail)" }
            if c.count == 9 && core.hasPrefix("0") { return "\(part(0, 2))-\(part(2, 5))-\(part(5))\(tail)" }
            if c.count == 10 && core.hasPrefix("1800") { return "\(part(0, 4))-\(part(4, 7))-\(part(7))\(tail)" }
        }
        if core.hasPrefix("+972") && c.count == 13 { return "+972 \(part(4, 6))-\(part(6, 9))-\(part(9))\(tail)" }
        return core + tail
    }

    /// Removes Unicode format characters (LRM, RLM, bidi embeddings and isolates, ZWJ, ZWNJ, BOM) and turns no-break spaces into spaces.
    public static func stripInvisible(_ s: String) -> String {
        var out = String.UnicodeScalarView()
        for sc in s.unicodeScalars {
            if sc.properties.generalCategory == .format { continue }
            out.append(sc == "\u{00A0}" || sc == "\u{202F}" ? " " : sc)
        }
        return String(out)
    }

    static func cleanDigits<S: StringProtocol>(_ s: S, allowPlus: Bool) -> String {
        var out = ""
        for sc in s.unicodeScalars {
            if sc.properties.generalCategory == .decimalNumber, let v = sc.properties.numericValue, v >= 0, v <= 9 {
                out.append(String(Int(v)))
            } else if sc == "*" || sc == "#" {
                out.unicodeScalars.append(sc)
            } else if (sc == "," || sc == ";") && !out.isEmpty {
                out.append(",")
            } else if (sc == "+" || sc == "\u{FF0B}") && allowPlus && out.isEmpty {
                out.append("+")
            }
            // everything else (spaces, -, ., (, ), letters) is formatting and dropped
        }
        while out.hasSuffix(",") { out.removeLast() }
        return out
    }

    private static func trimEnd(_ s: String) -> String {
        var t = Substring(s)
        while let last = t.unicodeScalars.last, last.properties.isWhitespace { t = t.dropLast() }
        return String(t)
    }

    private static func parseSipUri(_ input: String) -> DialTarget {
        var s = input.trimmed.trimmingCharacters(in: CharacterSet(charactersIn: "<>"))
        if !s.hasPrefixIgnoringCase("sip:") && !s.hasPrefixIgnoringCase("sips:") { s = "sip:" + s }
        // No white space / control characters / quotes inside the URI (header injection).
        let forbidden = "<>\"\\".unicodeScalars
        if s.unicodeScalars.contains(where: { $0.properties.isWhitespace || $0.isControl || forbidden.contains($0) }) || s.dotNetLength > 256 {
            return DialTarget(kind: .invalid, value: "", display: input)
        }
        guard let at = s.firstIndex(of: "@") else { return DialTarget(kind: .invalid, value: "", display: input) }
        let host = s[s.index(after: at)...].prefix { $0 != ";" && $0 != "?" }
        if host.isEmpty { return DialTarget(kind: .invalid, value: "", display: input) }
        // Strip URI headers (?Subject=...): a link must never add SIP headers.
        if let q = s.firstIndex(of: "?") { s = String(s[..<q]) }
        return DialTarget(kind: .sipUri, value: s, display: s)
    }
}
