import Foundation

/// The strings the engine needs to add an account (ivr_account_config). The password is passed separately, from the Keychain.
public struct EngineAccountConfig: Equatable, Sendable {
    public let idUri: String
    public let registrarUri: String
    public let proxyUri: String?
    public let authUsername: String
    public let realm: String
    public let transport: SipTransport
    public let regExpires: Int
    public let srtp: SrtpMode
    public let srtpSecureSignaling: Bool
}

/// SIP URI helpers. Port of windows/src/IVRTOP.Dialer.Sip/SipUriUtil.cs (BuildDestination, HostPort, BuildConfig, QuoteDisplay).
public enum SipUri {
    private static let unreserved = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~")

    /// Uri.EscapeDataString: everything except RFC 3986 unreserved characters is percent-encoded.
    static func escapeData(_ s: String) -> String {
        s.addingPercentEncoding(withAllowedCharacters: unreserved) ?? s
    }

    private static let nameAddrRegex = try! NSRegularExpression(
        pattern: #"^\s*(?:"(?<name>(?:[^"\\]|\\.)*)"|(?<name2>[^<]*?))\s*<(?<uri>[^>]+)>"#)

    /// Parses `"Display" <sip:user@host>` or a bare URI.
    public static func parseNameAddr(_ s: String?) -> (display: String?, uri: String) {
        guard let s, !s.isBlank else { return (nil, "") }
        let ns = s as NSString
        guard let m = nameAddrRegex.firstMatch(in: s, range: NSRange(location: 0, length: ns.length)) else {
            return (nil, s.trimmed.trimmingCharacters(in: CharacterSet(charactersIn: "<>")))
        }
        func group(_ name: String) -> String? {
            let r = m.range(withName: name)
            return r.location == NSNotFound ? nil : ns.substring(with: r)
        }
        let name = group("name").map { $0.replacingOccurrences(of: "\\\"", with: "\"") } ?? group("name2")?.trimmed ?? ""
        return (name.isBlank ? nil : name, group("uri") ?? "")
    }

    /// User part of a SIP/tel URI ("sip:0501234567@pbx;user=phone" → "0501234567").
    public static func userPart(_ uri: String) -> String {
        var u = Substring(uri)
        if let colon = u.firstIndex(of: ":"), u.distance(from: u.startIndex, to: colon) < 6 { u = u[u.index(after: colon)...] }
        if let at = u.firstIndex(of: "@") { u = u[..<at] }
        if let semi = u.firstIndex(where: { $0 == ";" || $0 == "?" }) { u = u[..<semi] }
        return PercentDecoding.decode(u, plusAsSpace: false)
    }

    public static func transportParam(_ t: SipTransport) -> String {
        switch t {
        case .tcp: return ";transport=tcp"
        case .tls: return ";transport=tls"
        case .udp: return ";transport=udp"
        case .auto: return ""
        }
    }

    /// Domain plus port when it is not a default port; bare IPv6 addresses get brackets.
    public static func hostPort(_ a: SipAccount) -> String {
        let colons = a.domain.filter { $0 == ":" }.count
        let host = colons > 1 && !a.domain.hasPrefix("[") ? "[\(a.domain)]" : a.domain
        if let port = a.port, port > 0, port != 5060, port != 5061 { return "\(host):\(port)" }
        return host
    }

    /// The registrar's host[:port]: the account's registrar when set (SipUriUtil.BuildConfig), else hostPort.
    static func registrarHost(_ a: SipAccount) -> String {
        guard let r = a.registrar?.trimmed, !r.isEmpty else { return hostPort(a) }
        return r.hasPrefixIgnoringCase("sip:") ? String(r.dropFirst(4)) : r
    }

    /// Escapes a display name for use inside a quoted SIP display-name (with the trailing space), or "" when empty.
    public static func quoteDisplay(_ name: String?) -> String {
        guard let name, !name.isBlank else { return "" }
        let escaped = name.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"")
            .replacingOccurrences(of: "\r", with: "").replacingOccurrences(of: "\n", with: "")
        return "\"\(escaped)\" "
    }

    /// Request URI for a dial target, applying the account's number format and transport.
    /// Trailing ",123" pause sequences are DTMF after connect, not part of the request URI.
    public static func destination(_ target: DialTarget, account: SipAccount, defaultCountryCode: String = "972") -> String {
        if target.kind == .sipUri { return target.value }
        var number = PhoneNumberNormalizer.applyDialFormat(target.value, account.dialFormat, defaultCountryCode: defaultCountryCode)
        if let comma = number.firstIndex(of: ",") { number = String(number[..<comma]) }
        let user = escapeData(number).replacingOccurrences(of: "%2B", with: "+").replacingOccurrences(of: "%2A", with: "*")
        return "sip:\(user)@\(hostPort(account))\(transportParam(account.transport))"
    }

    /// DTMF digits to send after the call connects (the part after the first ","), or "".
    public static func postDialDigits(_ target: DialTarget) -> String {
        guard target.kind != .sipUri, let comma = target.value.firstIndex(of: ",") else { return "" }
        return String(target.value[comma...])
    }

    /// What to show for the target of a received transfer (REFER): the user part of a sip: / sips: URI, percent-decoded,
    /// without invisible or control characters, at most 64 characters; the host when there is no user part. nil when it
    /// is not a SIP URI. The engine has already checked the URI; this is only the label (and the number for contacts).
    public static func transferTargetLabel(_ uri: String) -> String? {
        let rest: Substring
        if uri.lowercased().hasPrefix("sip:") { rest = uri.dropFirst(4) }
        else if uri.lowercased().hasPrefix("sips:") { rest = uri.dropFirst(5) }
        else { return nil }
        let addr = rest.prefix { $0 != ";" && $0 != "?" && $0 != ">" }
        let raw = addr.firstIndex(of: "@").map { addr[..<$0] } ?? addr.prefix { $0 != ":" }
        let decoded = String(raw).removingPercentEncoding ?? String(raw)
        let kept = PhoneNumberNormalizer.stripInvisible(decoded).unicodeScalars.filter {
            !CharacterSet.controlCharacters.contains($0)
        }
        let label = String(String.UnicodeScalarView(kept)).trimmingCharacters(in: .whitespaces)
        return label.isEmpty ? nil : String(label.prefix(64))
    }

    /// Engine account configuration. "sips:" is deliberately not used (Asterisk support is inconsistent); TLS is
    /// enforced by binding the account to the TLS transport in the native layer, which never falls back to UDP/TCP.
    public static func engineConfig(_ a: SipAccount, regExpires: Int = 300) -> EngineAccountConfig {
        let tp = transportParam(a.transport)
        var proxy: String?
        if let raw = a.outboundProxy?.trimmed, !raw.isEmpty {
            var p = raw.hasPrefixIgnoringCase("sip") ? raw : "sip:" + raw
            if p.range(of: ";lr", options: .caseInsensitive) == nil { p += ";lr" }
            if !tp.isEmpty && p.range(of: "transport=", options: .caseInsensitive) == nil { p += tp }
            proxy = p
        }
        let auth = a.authUsername.flatMap { $0.isBlank ? nil : $0 } ?? a.username
        return EngineAccountConfig(
            idUri: "\(quoteDisplay(a.displayName))<sip:\(escapeData(a.username))@\(a.domain)>",
            registrarUri: "sip:\(registrarHost(a))\(tp)",
            proxyUri: proxy,
            authUsername: auth,
            realm: "*",
            transport: a.transport,
            regExpires: min(max(regExpires, 60), 3600),
            srtp: a.srtp,
            srtpSecureSignaling: a.srtp == .mandatory && a.transport == .tls)
    }
}
