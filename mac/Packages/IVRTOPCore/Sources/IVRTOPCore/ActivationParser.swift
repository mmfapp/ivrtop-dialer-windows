import Foundation

public enum ActivationKind: String, Sendable {
    case none = "None", openMain = "OpenMain", background = "Background", setup = "Setup", dial = "Dial",
         showContact = "ShowContact", invalid = "Invalid"
}

/// What a link asks the app to do. Setup parameters contain passwords: description and Mirror never show them.
public struct ActivationRequest: Equatable, Sendable, CustomStringConvertible, CustomDebugStringConvertible, CustomReflectable {
    public let kind: ActivationKind
    public let parameters: [String: String]
    public let source: String?

    public init(kind: ActivationKind, parameters: [String: String] = [:], source: String? = nil) {
        self.kind = kind
        self.parameters = parameters
        self.source = source
    }

    public static let none = ActivationRequest(kind: .none)
    public static func invalid(_ why: String) -> ActivationRequest { ActivationRequest(kind: .invalid, parameters: ["reason": why]) }
    public func get(_ key: String) -> String? { parameters[key] }

    public var description: String {
        switch kind {
        case .invalid: return "Invalid(\(parameters["reason"] ?? ""))"
        case .setup: return "Setup(\(source ?? ""))"
        default: return "\(kind.rawValue)(\(source ?? ""))"
        }
    }
    public var debugDescription: String { description }
    public var customMirror: Mirror { Mirror(self, children: ["request": description]) }
}

/// Parses and VALIDATES everything that can arrive from outside the process: ivrtop-dialer:// links, https setup links
/// (Universal Links later), and the tel:/sip:/sips:/callto: handlers. Port of windows/src/IVRTOP.Dialer.Core/Activation/ActivationRequest.cs;
/// both run contracts/test-vectors/activation.json.
/// Credentials are accepted ONLY on setup links and saved only after the user confirms. Dial requests only pre-fill
/// the number: the user still presses Call (CLAUDE.md rule 4).
public enum ActivationParser {
    public static let scheme = "ivrtop-dialer"
    static let maxUriLength = 2048
    private static let guidRegex = try! NSRegularExpression(pattern: "^[0-9a-fA-F-]{32,36}$")

    public static func fromURL(_ url: URL) -> ActivationRequest { fromURI(url.absoluteString) }

    public static func fromURI(_ raw: String?) -> ActivationRequest {
        guard let raw, !raw.isBlank else { return .none }
        let text = raw.trimmed.trimmingCharacters(in: CharacterSet(charactersIn: "\""))
        if text.dotNetLength > maxUriLength { return .invalid("too-long") }
        guard let colon = text.firstIndex(of: ":"), colon != text.startIndex else { return .invalid("no-scheme") }

        switch text[..<colon].lowercased() {
        case "tel", "callto", "sip", "sips":
            return dialFrom(text, source: text[..<colon].lowercased())
        case scheme:
            return fromAppURI(text)
        case "https":
            // https://ivr.top/dialer/mac?user=..&pass=.. (Universal Link, or a pasted link)
            guard let web = SimpleURI(text), SetupLink.isWebSetupURI(web) else { return .invalid("unsupported-url") }
            let p = SetupLink.readParameters(web.query.isEmpty ? web.fragment : web.query)
            switch SetupLink.parse(p) {
            case .success: return ActivationRequest(kind: .setup, parameters: p, source: "web")
            case .failure(let e): return .invalid(e.code)
            }
        default:
            return .invalid("unsupported-scheme")
        }
    }

    private static func fromAppURI(_ raw: String) -> ActivationRequest {
        guard let uri = SimpleURI(raw) else { return .invalid("malformed") }
        let action = (uri.host + uri.path).trimmingCharacters(in: CharacterSet(charactersIn: "/")).lowercased()
        let q = SetupLink.readParameters(uri.query)

        // Only the setup action may carry credentials; any other action carrying them is rejected.
        if action != "setup" && action != "provision" {
            for forbidden in ["password", "pass", "p", "pwd", "secret"] where q[forbidden] != nil {
                return .invalid("credentials-in-url")
            }
        }

        switch action {
        case "", "open":
            return ActivationRequest(kind: .openMain, source: scheme)

        case "setup", "provision":
            // Credentials link: validated here, saved only after the user confirms in the app.
            switch SetupLink.parse(q) {
            case .success: return ActivationRequest(kind: .setup, parameters: q, source: scheme)
            case .failure(let e): return .invalid(e.code)
            }

        case "call", "dial":
            let number = q["number"] ?? q["to"] ?? ""
            let r = dialFrom("tel:" + number, source: scheme)
            if r.kind != .dial { return r }
            var p = r.parameters
            if let account = q["account"], guidRegex.firstMatch(in: account, range: NSRange(account.startIndex..., in: account)) != nil {
                p["account"] = account
            }
            if let name = q["name"], name.dotNetLength <= 80 { p["name"] = name }
            return ActivationRequest(kind: .dial, parameters: p, source: r.source)

        case "contact":
            let t = PhoneNumberNormalizer.parse(q["number"])
            if t.kind == .empty || t.kind == .invalid { return .invalid("bad-number") }
            return ActivationRequest(kind: .showContact, parameters: ["number": t.value], source: scheme)

        default:
            return .invalid("unknown-action")
        }
    }

    private static func dialFrom(_ raw: String, source: String) -> ActivationRequest {
        let t = PhoneNumberNormalizer.parse(raw)
        if t.kind == .empty || t.kind == .invalid { return .invalid("bad-number") }
        return ActivationRequest(kind: .dial, parameters: ["number": t.value], source: source)
    }
}
