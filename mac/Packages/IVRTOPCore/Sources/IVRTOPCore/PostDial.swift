import Foundation

public enum PostDialStep: Equatable, Sendable {
    case pause
    case digits(String)
}

/// DTMF after the call is answered: the part of a dialled number after the first "," ("100,,5" dials 100, waits 4 s, then
/// sends 5). Same rule as SendPausedDtmfAsync in windows/src/IVRTOP.Dialer.Sip/CallManager.cs: every "," is a 2 s pause, and
/// the digits before it are sent first. PhoneNumberNormalizer already turns ";" into ",". Characters that are not DTMF
/// are skipped (Windows passes them to the engine, which rejects them).
public enum PostDial {
    public static let pauseSeconds = 2.0
    static let dtmf = Set("0123456789*#ABCD")

    public static func steps(_ sequence: String) -> [PostDialStep] {
        var out: [PostDialStep] = []
        var digits = ""
        for ch in sequence {
            if ch == "," {
                if !digits.isEmpty { out.append(.digits(digits)); digits = "" }
                out.append(.pause)
            } else if let up = ch.uppercased().first, dtmf.contains(up) {
                digits.append(up)
            }
        }
        if !digits.isEmpty { out.append(.digits(digits)) }
        return out
    }
}
