import Foundation

/// The account fields the user edits on the Mac: the editable part of Windows' AccountEditorViewModel. The connection
/// details (server, user, password, transport) come from the setup link and are not edited here.
/// Everything typed is checked before anything is saved.
public struct AccountEdit: Equatable, Sendable {
    public enum Problem: String, Error, Sendable {
        case invalidPhoneNumber = "AccountEditor_InvalidPhone"
        case invalidVoicemail = "AccountEditor_InvalidVoicemail"
        case invalidCallerId = "AccountEditor_InvalidCallerId"
    }

    public static let maxNameLength = 64

    public var displayName: String
    public var phoneNumber: String
    public var voicemailNumber: String
    public var dialFormat: DialNumberFormat
    public var dtmfMode: DtmfMode
    /// Allowed outgoing caller IDs, comma separated (CallerIdRules.parseList).
    public var callerIds: String

    public init(_ account: SipAccount) {
        displayName = account.displayName
        phoneNumber = account.phoneNumber
        voicemailNumber = account.voicemailNumber ?? ""
        dialFormat = account.dialFormat
        dtmfMode = account.dtmfMode
        callerIds = CallerIdRules.allowed(account).joined(separator: ", ")
    }

    /// The account with these values, or the first problem. An empty name becomes user@domain (as on Windows);
    /// numbers are stored normalized ("*97", "0501234567"), and an empty one means none.
    public func applied(to account: SipAccount) -> Result<SipAccount, Problem> {
        var a = account
        let name = String(String.UnicodeScalarView(Self.clean(displayName).unicodeScalars.filter {
            !CharacterSet.controlCharacters.contains($0)
        }))
        a.displayName = name.isEmpty ? "\(a.username)@\(a.domain)" : String(name.prefix(Self.maxNameLength))

        guard let phone = Self.number(phoneNumber) else { return .failure(.invalidPhoneNumber) }
        a.phoneNumber = phone
        guard let voicemail = Self.number(voicemailNumber) else { return .failure(.invalidVoicemail) }
        a.voicemailNumber = voicemail.isEmpty ? nil : voicemail
        a.dialFormat = dialFormat
        a.dtmfMode = dtmfMode
        let ids = CallerIdRules.parseList(callerIds)
        guard ids.invalid.isEmpty else { return .failure(.invalidCallerId) }
        a.allowedCallerIds = ids.numbers.isEmpty ? nil : ids.numbers
        if let chosen = CallerIdRules.normalize(a.outgoingCallerId), ids.numbers.contains(chosen) {
            a.outgoingCallerId = chosen
        } else {
            a.outgoingCallerId = nil
        }
        return .success(a)
    }

    /// Keeps what a setup link does not carry when the link updates an existing account: the voicemail number, the dial
    /// format, the DTMF mode, the caller ID choice, and the name the user chose if the link has none.
    public static func keepingLocalFields(_ fromLink: SipAccount, existing: SipAccount, linkHasName: Bool) -> SipAccount {
        var a = fromLink
        a.voicemailNumber = existing.voicemailNumber
        a.dialFormat = existing.dialFormat
        a.dtmf = existing.dtmf
        a.allowedCallerIds = existing.allowedCallerIds
        a.outgoingCallerId = existing.outgoingCallerId
        if !linkHasName { a.displayName = existing.displayName }
        if a.phoneNumber.isEmpty { a.phoneNumber = existing.phoneNumber }
        return a
    }

    /// "" for an empty field, the normalized number, or nil when it cannot be dialed.
    private static func number(_ text: String) -> String? {
        let t = PhoneNumberNormalizer.parse(text)
        switch t.kind {
        case .empty: return ""
        case .invalid: return nil
        default: return t.value
        }
    }

    private static func clean(_ s: String) -> String {
        PhoneNumberNormalizer.stripInvisible(s).trimmingCharacters(in: .whitespacesAndNewlines)
    }
}
