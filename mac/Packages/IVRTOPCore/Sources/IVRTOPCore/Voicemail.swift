import Foundation

/// Voicemail counts of one account, from MWI (RFC 3842 "message-summary" NOTIFYs) as the engine reports them.
public struct VoicemailStatus: Equatable, Sendable {
    public var newMessages: Int
    public var oldMessages: Int

    public init(newMessages: Int, oldMessages: Int) {
        self.newMessages = max(0, newMessages)
        self.oldMessages = max(0, oldMessages)
    }

    /// Notify only when the number of new messages went up, as Windows does (IncomingCallCoordinator): not when
    /// messages were heard or deleted, and not when the PBX repeats the same count (on every subscription refresh).
    public static func shouldNotify(previous: VoicemailStatus?, current: VoicemailStatus) -> Bool {
        current.newMessages > (previous?.newMessages ?? 0)
    }
}

/// The voicemail number in an MWI NOTIFY's `Message-Account` (RFC 3842). Asterisk sends the endpoint's
/// `voicemail_extension` there, or else the subscriber's own URI, so the account's own user is never taken.
/// Same rule as Windows (`MessageAccount.VoicemailNumber`); shared vectors in contracts/test-vectors/message-account.json.
public enum MessageAccount {
    /// The dialable user part of a sip:/sips: URI (1-32 characters: an optional leading +, then digits, * and #),
    /// unless it is `ownUser`; else nil.
    public static func voicemailNumber(_ header: String?, ownUser: String?) -> String? {
        guard var s = header?.trimmingCharacters(in: .whitespacesAndNewlines), !s.isEmpty else { return nil }
        if s.count >= 2, s.first == "<", s.last == ">" {
            s = String(s.dropFirst().dropLast()).trimmingCharacters(in: .whitespacesAndNewlines)
        }
        guard let colon = s.firstIndex(of: ":") else { return nil }
        let scheme = s[..<colon].lowercased()
        guard scheme == "sip" || scheme == "sips" else { return nil }
        let rest = s[s.index(after: colon)...]
        guard let at = rest.firstIndex(of: "@"), at > rest.startIndex else { return nil }
        var user = rest[..<at]
        if let semi = user.firstIndex(of: ";") { user = user[..<semi] }

        guard (1...32).contains(user.count) else { return nil }
        let body = user.first == "+" ? user.dropFirst() : user[...]
        guard !body.isEmpty, body.allSatisfy({ ("0"..."9").contains($0) || $0 == "*" || $0 == "#" }) else { return nil }
        if let own = ownUser?.trimmingCharacters(in: .whitespaces),
           String(user).caseInsensitiveCompare(own) == .orderedSame { return nil }
        return String(user)
    }
}
