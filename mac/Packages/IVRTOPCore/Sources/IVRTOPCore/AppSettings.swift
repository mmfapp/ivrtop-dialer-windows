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
    /// Local sound for keypad presses (the dialer and DTMF in a call).
    public var keypadTones = true

    public init() {}

    private enum CodingKeys: String, CodingKey {
        case ringtone, ringerVolume, inputDeviceUID, outputDeviceUID, ringerDeviceUID, keypadTones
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
        if let v = value(Bool.self, .keypadTones) { keypadTones = v }
    }

    /// A device UID as CoreAudio gives it: non-blank, at most 512 UTF-16 units, no control characters.
    static func validUID(_ s: String?) -> String? {
        guard let s, !s.isBlank, s.dotNetLength <= 512 else { return nil }
        guard !s.unicodeScalars.contains(where: { CharacterSet.controlCharacters.contains($0) }) else { return nil }
        return s
    }
}
