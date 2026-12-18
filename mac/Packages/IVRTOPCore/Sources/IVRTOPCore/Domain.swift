import Foundation

// Domain types, mirroring windows/src/IVRTOP.Dialer.Domain. Raw values are the C# enum names (used by the shared test vectors).

public enum SipTransport: String, Codable, CaseIterable, Sendable {
    case auto, udp, tcp, tls
}

public enum SrtpMode: String, Codable, Sendable {
    case disabled, optional, mandatory
}

public enum DialNumberFormat: String, Codable, Sendable {
    case asTyped = "AsTyped", israeliLocal = "IsraeliLocal", e164 = "E164"
}

/// How keypad digits reach the far end (Windows DtmfMode). In-band is not offered on the Mac yet. An unknown stored value
/// (a newer or Windows-only mode) reads as RFC 4733, the default.
public enum DtmfMode: String, Codable, CaseIterable, Sendable {
    case rfc4733 = "Rfc4733", sipInfo = "SipInfo", inBand = "InBand"

    public init(from decoder: Decoder) throws {
        let raw = try decoder.singleValueContainer().decode(String.self)
        self = DtmfMode(rawValue: raw) ?? .rfc4733
    }

    /// The method number of ivr_call_send_dtmf (IVR_DTMF_RFC4733 = 0, IVR_DTMF_SIP_INFO = 1, IVR_DTMF_INBAND = 2).
    public var engineMethod: Int32 {
        switch self {
        case .rfc4733: return 0
        case .sipInfo: return 1
        case .inBand: return 2
        }
    }
}

/// A SIP account as stored in settings. The password is NOT here: it lives only in the Keychain.
public struct SipAccount: Codable, Identifiable, Equatable, Sendable {
    public var id: UUID
    public var displayName: String
    public var phoneNumber: String
    public var username: String
    public var authUsername: String?
    public var domain: String
    public var port: Int?
    public var outboundProxy: String?
    /// Registrar "host:port" when it is not the domain (found by auto-detection, e.g. an SRV target), else nil.
    public var registrar: String?
    public var transport: SipTransport
    public var srtp: SrtpMode
    public var isEnabled: Bool
    public var dialFormat: DialNumberFormat
    /// The number that calls the account's voicemail ("*97"), set by the user; nil = none. Not part of setup links.
    public var voicemailNumber: String?
    /// Stored DTMF mode; nil (accounts saved before it existed) = RFC 4733. Read dtmfMode. Not part of setup links.
    public var dtmf: DtmfMode?
    /// Numbers the user may choose as the outgoing caller ID (P-Preferred-Identity); nil or empty = no choice offered.
    /// Not part of setup links. Read through CallerIdRules.allowed.
    public var allowedCallerIds: [String]?
    /// The chosen one, or nil for the PBX's own caller ID. Used only while it is allowed (CallerIdRules.preferredIdentity).
    public var outgoingCallerId: String?

    public var dtmfMode: DtmfMode {
        get { dtmf ?? .rfc4733 }
        set { dtmf = newValue }
    }

    public init(id: UUID = UUID(), displayName: String, phoneNumber: String = "", username: String, authUsername: String? = nil,
                domain: String, port: Int? = nil, outboundProxy: String? = nil, transport: SipTransport = .auto,
                srtp: SrtpMode = .disabled, isEnabled: Bool = true, dialFormat: DialNumberFormat = .asTyped,
                registrar: String? = nil, voicemailNumber: String? = nil, dtmfMode: DtmfMode = .rfc4733) {
        self.id = id
        self.displayName = displayName
        self.phoneNumber = phoneNumber
        self.username = username
        self.authUsername = authUsername
        self.domain = domain
        self.port = port
        self.outboundProxy = outboundProxy
        self.transport = transport
        self.srtp = srtp
        self.isEnabled = isEnabled
        self.dialFormat = dialFormat
        self.registrar = registrar
        self.voicemailNumber = voicemailNumber
        self.dtmf = dtmfMode
    }

    /// user@domain, compared case-insensitively to find the account a setup link updates.
    public var key: String { "\(username)@\(domain)".lowercased() }
}

public enum CallDirection: String, Codable, Sendable { case outgoing = "Outgoing", incoming = "Incoming" }

public enum CallState: String, Codable, Sendable {
    case idle = "Idle", calling = "Calling", remoteRinging = "RemoteRinging", earlyMedia = "EarlyMedia",
         incomingRinging = "IncomingRinging", connecting = "Connecting", active = "Active", localHold = "LocalHold",
         remoteHold = "RemoteHold", transferring = "Transferring", ending = "Ending", ended = "Ended"
}

public enum CallOutcome: String, Codable, Sendable {
    case unknown = "Unknown", answered = "Answered", missed = "Missed", rejected = "Rejected", cancelled = "Cancelled",
         failed = "Failed", busy = "Busy", blocked = "Blocked", answeredElsewhere = "AnsweredElsewhere",
         transferred = "Transferred", noAnswer = "NoAnswer"
}

public enum CallTrigger: String, Sendable {
    case dial, provisional180, provisional183, incoming, answer, confirmed, holdLocal, resumeLocal,
         remoteHoldOn, remoteHoldOff, transferStarted, transferFailed, hangup, disconnected
}

/// Registration state of one account, as shown to the user (same states as the Windows RegistrationState).
public enum RegistrationState: String, Codable, Sendable {
    case disabled = "Disabled", unregistered = "Unregistered", registering = "Registering", registered = "Registered",
         authFailed = "AuthFailed", failed = "Failed", unreachable = "Unreachable"
}
