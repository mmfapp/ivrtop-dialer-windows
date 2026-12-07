import Foundation

/// Removes secrets from any text that may end up in a log file or a support bundle: SIP digest responses, Authorization
/// headers, passwords (incl. setup-link pass= / pass2= … pass10=), bearer tokens, SRTP keys (a=crypto) and TURN credentials.
/// Port of windows/src/IVRTOP.Dialer.Core/Infrastructure/LogRedactor.cs (same patterns); both run contracts/test-vectors/redaction.json.
public enum LogRedactor {
    private static let rules: [(NSRegularExpression, String)] = [
        (re(#"((?:Proxy-)?Authorization\s*:\s*\w+)\s+[^\r\n]*"#), "$1 [REDACTED]"),
        (re(#"(a=crypto:\d+\s+\S+\s+inline:)[^\s|]+"#), "$1[REDACTED]"),
        (re(#"("?(?:password|passwd|pass|pwd|secret|token|device_secret|deviceSecret|access_token|refresh_token|setupToken)\d{0,2}"?\s*[:=]\s*"?)[^"&\s,;}]+"#), "$1[REDACTED]"),
        (re(#"(Bearer\s+)[A-Za-z0-9._~+/=-]+"#), "$1[REDACTED]"),
        (re(#"([?&#](?:token|code|pass\d{0,2}|p\d{0,2}|cid)=)[^&\s]+"#), "$1[REDACTED]"),
    ]

    private static func re(_ pattern: String) -> NSRegularExpression {
        try! NSRegularExpression(pattern: pattern, options: [.caseInsensitive])
    }

    public static func redact(_ text: String?) -> String {
        guard var t = text, !t.isEmpty else { return text ?? "" }
        for (regex, template) in rules {
            t = regex.stringByReplacingMatches(in: t, range: NSRange(t.startIndex..., in: t), withTemplate: template)
        }
        return t
    }
}
