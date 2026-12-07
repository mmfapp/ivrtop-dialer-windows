import Foundation
#if canImport(Darwin)
import Darwin
#else
import Glibc
#endif

/// Account details carried by a setup link. The password stays in memory only until it goes to the Keychain.
/// description / debugDescription / Mirror never show the password (it must not reach a log).
public struct SetupLinkData: Equatable, Sendable, CustomStringConvertible, CustomDebugStringConvertible, CustomReflectable {
    public let domain: String
    public let username: String
    public let password: String
    public let authUsername: String?
    public let displayName: String?
    public let transport: SipTransport
    public let port: Int?
    public let outboundProxy: String?

    public var description: String { "\(username)@\(domain)" }
    public var debugDescription: String { description }
    public var customMirror: Mirror { Mirror(self, children: ["account": description]) }
}

public struct SetupLinkError: Error, Equatable, Sendable {
    /// Same codes as Windows: bad-link, missing-fields, bad-domain, bad-user, bad-password, bad-name, bad-proxy, bad-port, bad-transport.
    public let code: String
    public init(_ code: String) { self.code = code }
}

/// Setup link with the SIP credentials inside it (no backend), the same format on every platform (contracts/deep-links.md):
///   https://ivr.top/dialer/mac?user=101&pass=SECRET            (or /dialer/windows: the same link works on both)
///   https://ivr.top/dialer/mac?user=101&pass=A&user2=102&pass2=B   (several accounts, up to 10)
///   ivrtop-dialer://setup?user=101&pass=SECRET                (what the web page hands to the app)
/// Optional per account (suffix 2..10 for extra accounts): domain, name, auth, transport (auto|udp|tcp|tls), port, proxy.
/// Port of windows/src/IVRTOP.Dialer.Core/Activation/SetupLink.cs; both run contracts/test-vectors/setup-links.json.
/// Every field is validated strictly; the app still asks the user to confirm before saving.
public enum SetupLink {
    /// IVRTOP PBX SIP domain used when the link has no "domain" parameter.
    public static let defaultDomain = "sip.ivr.top"
    public static let webHosts = ["ivr.top", "www.ivr.top"]
    public static let webPaths = ["/dialer/windows", "/dialer/mac"]
    public static let maxAccountsPerLink = 10
    static let maxTextLength = 4096

    private static let hostnameRegex = try! NSRegularExpression(
        pattern: #"^(?=.{1,253}$)(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)*[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?$"#)

    /// Query or fragment text → parameters (keys lowercased).
    public static func readParameters(_ query: String) -> [String: String] {
        QueryString.parse(query.drop(while: { $0 == "?" || $0 == "#" }))
    }

    static func isWebSetupURI(_ u: SimpleURI) -> Bool {
        var path = Substring(u.path)
        while path.hasSuffix("/") { path = path.dropLast() }
        return u.scheme == "https" && webHosts.contains(u.host) && webPaths.contains(path.lowercased())
    }

    /// True for an https setup link (https://ivr.top/dialer/mac|windows…).
    public static func isWebSetupLink(_ text: String) -> Bool {
        guard let u = SimpleURI(text.trimmed) else { return false }
        return isWebSetupURI(u)
    }

    /// Accepts the https link, an ivrtop-dialer:// link, or a bare "user=..&pass=.." string (pasted in the app).
    public static func parseText(_ text: String?) -> Result<[SetupLinkData], SetupLinkError> {
        guard let text, !text.isBlank, text.dotNetLength <= maxTextLength else { return .failure(.init("bad-link")) }
        let t = text.trimmed
        let query: String
        if let u = SimpleURI(t) {
            guard isWebSetupURI(u) || u.scheme == ActivationParser.scheme else { return .failure(.init("bad-link")) }
            query = u.query.isEmpty ? u.fragment : u.query
        } else if t.contains("=") {
            query = t
        } else {
            return .failure(.init("bad-link"))
        }
        return parse(readParameters(query))
    }

    /// Parses 1..10 accounts: "user/pass" (+ optional fields), then "user2/pass2", "user3/pass3", ...
    /// Keys must be lowercased (readParameters does that).
    public static func parse(_ p: [String: String]) -> Result<[SetupLinkData], SetupLinkError> {
        var list: [SetupLinkData] = []
        for i in 1...maxAccountsPerLink {
            let suffix = i == 1 ? "" : String(i)
            if !hasAny(p, suffix, ["user", "u", "username"]) {
                if i == 1 { return .failure(.init("missing-fields")) }
                continue
            }
            switch parseOne(p, suffix) {
            case .failure(let e):
                return .failure(e)
            case .success(let one):
                let duplicate = list.contains {
                    $0.username.lowercased() == one.username.lowercased() && $0.domain.lowercased() == one.domain.lowercased()
                }
                if !duplicate { list.append(one) }   // same account twice in one link
            }
        }
        return list.isEmpty ? .failure(.init("missing-fields")) : .success(list)
    }

    /// The account to save after the user confirms (the password goes to the Keychain separately).
    public static func toAccount(_ d: SetupLinkData) -> SipAccount {
        let digitsOnly = d.username.unicodeScalars.allSatisfy { ("0"..."9").contains($0) }
        return SipAccount(
            displayName: d.displayName ?? d.username,
            phoneNumber: digitsOnly && d.username.count >= 9 ? d.username : "",
            username: d.username,
            authUsername: d.authUsername,
            domain: d.domain,
            port: d.port,
            outboundProxy: d.outboundProxy,
            transport: d.transport,
            srtp: d.transport == .tls ? .optional : .disabled)
    }

    // MARK: - one account

    private static func hasAny(_ p: [String: String], _ suffix: String, _ keys: [String]) -> Bool {
        keys.contains { k in p[k + suffix].map { !$0.isBlank } ?? false }
    }

    private static func parseOne(_ p: [String: String], _ s: String) -> Result<SetupLinkData, SetupLinkError> {
        func get(_ keys: String...) -> String? {
            for k in keys { if let v = p[k + s], !v.isBlank { return v.trimmed } }
            return nil
        }
        func raw(_ keys: String...) -> String? {   // passwords are not trimmed
            for k in keys { if let v = p[k + s], !v.isEmpty { return v } }
            return nil
        }

        // Own domain → otherwise the first account's domain (extra accounts) → otherwise the IVRTOP default.
        var domainText = get("domain", "d", "server", "host")
        if domainText == nil && !s.isEmpty {
            domainText = ["domain", "d", "server", "host"].lazy.compactMap { p[$0]?.trimmed }.first { !$0.isEmpty }
        }
        let user = get("user", "u", "username")
        let pass = raw("pass", "p", "password")
        let auth = get("auth", "a", "authuser")
        let name = get("name", "n")
        let transportText = get("transport", "t")
        let portText = get("port")
        let proxy = get("proxy")

        guard let user, let pass, !pass.isEmpty else { return .failure(.init("missing-fields")) }

        var domain = (domainText ?? defaultDomain).replacingOccurrences(of: "sip:", with: "", options: .caseInsensitive)
        var port: Int?
        if let colon = domain.lastIndex(of: ":"), colon != domain.startIndex, domain.firstIndex(of: ":") == colon,
           let embedded = Int(domain[domain.index(after: colon)...].trimmed) {
            port = embedded
            domain = String(domain[..<colon])
        }
        if !isValidHost(domain) { return .failure(.init("bad-domain")) }
        if !isValidUser(user) || (auth.map { !isValidUser($0) } ?? false) { return .failure(.init("bad-user")) }
        if pass.dotNetLength > 128 || pass.unicodeScalars.contains(where: { $0.isControl }) { return .failure(.init("bad-password")) }
        if let name, name.dotNetLength > 80 || name.unicodeScalars.contains(where: { $0.isControl }) { return .failure(.init("bad-name")) }
        if let proxy {
            let host = proxy.replacingOccurrences(of: "sip:", with: "", options: .caseInsensitive).components(separatedBy: ":")[0]
            if !isValidHost(host) { return .failure(.init("bad-proxy")) }
        }
        if let portText {
            guard let pp = Int(portText.trimmed), (1...65535).contains(pp) else { return .failure(.init("bad-port")) }
            port = pp
        }
        let transport: SipTransport
        switch transportText?.lowercased() ?? "auto" {
        case "", "auto": transport = .auto
        case "udp": transport = .udp
        case "tcp": transport = .tcp
        case "tls": transport = .tls
        default: return .failure(.init("bad-transport"))
        }
        return .success(SetupLinkData(domain: domain, username: user, password: pass, authUsername: auth, displayName: name,
                                      transport: transport, port: port, outboundProxy: proxy))
    }

    static func isValidHost(_ host: String) -> Bool {
        let range = NSRange(host.startIndex..., in: host)
        if hostnameRegex.firstMatch(in: host, range: range) != nil { return true }
        let ip = host.trimmingCharacters(in: CharacterSet(charactersIn: "[]"))
        var v4 = in_addr()
        var v6 = in6_addr()
        return inet_pton(AF_INET, ip, &v4) == 1 || inet_pton(AF_INET6, ip, &v6) == 1
    }

    static func isValidUser(_ user: String) -> Bool {
        (1...64).contains(user.dotNetLength) && !user.unicodeScalars.contains {
            $0.properties.isWhitespace || $0.isControl || "<>\"@:;".unicodeScalars.contains($0)
        }
    }
}
