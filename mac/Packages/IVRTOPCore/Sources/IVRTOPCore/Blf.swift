import Foundation

/// The state of a monitored extension (BLF), as the Windows BlfState. The engine maps Asterisk's PIDF notes
/// (Ready / On the phone / Ringing / On hold / Unavailable) to these values (enum ivr_blf in ivrtop_sip.h).
public enum BlfState: String, Sendable, CaseIterable {
    case unknown = "Unknown", available = "Available", busy = "Busy", ringing = "Ringing", offline = "Offline", onHold = "OnHold"

    /// ivr_blf: UNKNOWN 0, AVAILABLE 1, BUSY 2, RINGING 3, OFFLINE 4, HOLD 5.
    public init(engineValue: Int) {
        switch engineValue {
        case 1: self = .available
        case 2: self = .busy
        case 3: self = .ringing
        case 4: self = .offline
        case 5: self = .onHold
        default: self = .unknown
        }
    }
}

/// The list of extensions to monitor (Windows ExtensionsViewModel / PresenceManager rules).
public enum BlfExtensions {
    /// The engine has 128 presence slots (IVR_MAX_BUDDIES); Windows takes at most 200.
    public static let maxCount = 128
    static let maxLength = 32

    /// An extension as Windows accepts it: ASCII letters and digits, * # - _ . (it becomes the user part of a SIP URI).
    public static func isValid(_ ext: String) -> Bool {
        guard !ext.isEmpty, ext.count <= maxLength else { return false }
        return ext.unicodeScalars.allSatisfy { u in
            (u.value < 0x80 && (CharacterSet.alphanumerics.contains(u))) || "*#-_.".unicodeScalars.contains(u)
        }
    }

    /// "101, 102 103;104" -> the valid extensions in the order typed, without repeats, at most maxCount.
    /// invalid: how many entries were dropped because they are not extensions.
    public static func parse(_ text: String) -> (list: [String], invalid: Int) {
        let parts = text.components(separatedBy: CharacterSet(charactersIn: ", ;\t\r\n")).filter { !$0.isEmpty }
        var seen = Set<String>(), list: [String] = [], invalid = 0
        for p in parts {
            guard isValid(p) else { invalid += 1; continue }
            if seen.insert(p).inserted && list.count < maxCount { list.append(p) }
        }
        return (list, invalid)
    }

    /// Keeps the valid, distinct entries of a stored list (settings.json may be old or hand-edited).
    public static func cleaned(_ list: [String]) -> [String] {
        var seen = Set<String>()
        return Array(list.filter { isValid($0) && seen.insert($0).inserted }.prefix(maxCount))
    }

    /// The presence URI on the account's PBX (PresenceManager: sip:ext@host[:port][;transport=...]).
    public static func uri(_ ext: String, account: SipAccount) -> String {
        "sip:\(ext)@\(SipUri.hostPort(account))\(SipUri.transportParam(account.transport))"
    }
}
