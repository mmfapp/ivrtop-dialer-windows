import Foundation

/// The Mac app's settings, stored as JSON (settings.json). No secrets here: passwords live only in the Keychain.
/// Reading is lenient: a missing, unknown or out-of-range value falls back to its default instead of losing the whole
/// file, because the file can be old, hand-edited or damaged.
public struct AppSettings: Codable, Equatable {
    /// One of ToneSynth.ringtoneIds.
    public var ringtone = "default"
    /// 0...1.
    public var ringerVolume = 1.0
    /// CoreAudio device UIDs; nil = the system default device.
    public var inputDeviceUID: String?
    public var outputDeviceUID: String?
    /// Where incoming calls ring (e.g. the speakers while the call itself is on a headset). nil = the system default output.
    public var ringerDeviceUID: String?
    /// "Also ring on the headset": an incoming call rings on the call device too (quieter), as on Windows. Off by default.
    public var ringOnBothDevices = false
    /// Echo cancellation in calls (the engine's WebRTC AEC3 filter). On by default, as on Windows.
    public var echoCancellation = true
    /// Local sound for keypad presses (the dialer and DTMF in a call).
    public var keypadTones = true
    /// A second call may ring during a call (a short tone in the call's device); off = it gets 486 Busy. On by default, as Windows.
    public var callWaiting = true
    /// Caller names from macOS Contacts when the number is not a saved contact (read-only, in memory). Off by default:
    /// turning it on asks macOS for access.
    public var macContacts = false
    /// Do Not Disturb (manual switch, schedule, exceptions, and the action: silence, reject, voicemail or forward).
    public var dnd = DndSettings()
    public var blockMode: BlockListMode = .blockList
    public var blockAnonymous = false
    public var blockRules: [BlockRule] = []
    /// Extensions monitored with BLF (the Extensions page), in the order the user typed them.
    public var blfExtensions: [String] = []

    public static let maxBlockRules = 1000

    public init() {}

    /// ivr_audio_flags for the engine (ivrtop_sip.h): IVR_AUDIO_EC = 1.
    public var engineAudioFlags: Int32 {
        echoCancellation ? 1 : 0
    }

    /// The incoming-call decision with these settings (IncomingCallPolicy).
    public func decide(_ ctx: IncomingContext) -> IncomingDecision {
        IncomingCallPolicy.decide(ctx, dnd: dnd, blockMode: blockMode, blockAnonymous: blockAnonymous, rules: blockRules)
    }

    private enum CodingKeys: String, CodingKey {
        case ringtone, ringerVolume, inputDeviceUID, outputDeviceUID, ringerDeviceUID, ringOnBothDevices, keypadTones, callWaiting
        case macContacts, echoCancellation
        case dnd, blockMode, blockAnonymous, blockRules, blfExtensions
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        func value<T: Decodable>(_ type: T.Type, _ key: CodingKeys) -> T? {
            (try? c.decodeIfPresent(type, forKey: key)) ?? nil
        }
        self.init()
        if let v = value(String.self, .ringtone), ToneSynth.ringtoneIds.contains(v) { ringtone = v }
        if let v = value(Double.self, .ringerVolume), v.isFinite { ringerVolume = min(max(v, 0), 1) }
        inputDeviceUID = Self.validUID(value(String.self, .inputDeviceUID))
        outputDeviceUID = Self.validUID(value(String.self, .outputDeviceUID))
        ringerDeviceUID = Self.validUID(value(String.self, .ringerDeviceUID))
        if let v = value(Bool.self, .ringOnBothDevices) { ringOnBothDevices = v }
        if let v = value(Bool.self, .keypadTones) { keypadTones = v }
        if let v = value(Bool.self, .echoCancellation) { echoCancellation = v }
        if let v = value(Bool.self, .callWaiting) { callWaiting = v }
        if let v = value(Bool.self, .macContacts) { macContacts = v }
        if let v = value(DndSettings.self, .dnd) { dnd = v }
        if let v = value(String.self, .blockMode), let m = BlockListMode(rawValue: v) { blockMode = m }
        if let v = value(Bool.self, .blockAnonymous) { blockAnonymous = v }
        if let list = value([LossyItem<BlockRule>].self, .blockRules) {
            blockRules = Array(list.compactMap(\.value).prefix(Self.maxBlockRules))
        }
        if let list = value([LossyItem<String>].self, .blfExtensions) {
            blfExtensions = BlfExtensions.cleaned(list.compactMap(\.value))
        }
    }

    /// A device UID as CoreAudio gives it: non-blank, at most 512 UTF-16 units, no control characters.
    static func validUID(_ s: String?) -> String? {
        guard let s, !s.isBlank, s.dotNetLength <= 512 else { return nil }
        guard !s.unicodeScalars.contains(where: { CharacterSet.controlCharacters.contains($0) }) else { return nil }
        return s
    }
}
