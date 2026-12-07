import Foundation

/// The app's own ringtones and keypad tones as 16-bit mono PCM WAV, so there are no third-party sound files (and no sound
/// licences). Port of windows/src/IVRTOP.Dialer.Audio/ToneSynth.cs: the same ids, notes and timings, so both apps ring alike.
/// Short attack/release envelopes avoid clicks.
public enum ToneSynth {
    public static let sampleRate = 44100

    /// Ringtone ids, as on Windows ("default" = IVRTOP Classic).
    public static let ringtoneIds = ["default", "soft", "pulse", "call-waiting"]

    private static let dtmf: [Character: (low: Double, high: Double)] = [
        "1": (697, 1209), "2": (697, 1336), "3": (697, 1477),
        "4": (770, 1209), "5": (770, 1336), "6": (770, 1477),
        "7": (852, 1209), "8": (852, 1336), "9": (852, 1477),
        "*": (941, 1209), "0": (941, 1336), "#": (941, 1477),
    ]

    /// The local keypad sound for a digit (empty for anything else).
    public static func keypadTone(_ key: Character, ms: Int = 110) -> Data {
        guard let f = dtmf[key] else { return Data() }
        let n = sampleRate * ms / 1000
        var s = [Int16](repeating: 0, count: n)
        for i in 0..<n {
            let t = Double(i) / Double(sampleRate)
            let v = 0.18 * (sin(2 * Double.pi * f.low * t) + sin(2 * Double.pi * f.high * t))
            s[i] = Int16(v * envelope(i, n, rampMs: 4) * Double(Int16.max))
        }
        return wav(s)
    }

    /// One loop period of a ringtone (the player loops it). Unknown ids give the default ringtone.
    public static func ringtone(_ id: String) -> Data {
        switch id {
        case "soft":
            return sequence([(659.25, 988.0, 260), (0, 0, 80), (783.99, 1174.66, 420), (0, 0, 2200)], amp: 0.22)
        case "pulse":
            return sequence([(440, 480, 400), (0, 0, 200), (440, 480, 400), (0, 0, 2000)], amp: 0.25)
        case "call-waiting":
            return sequence([(440, 0, 200), (0, 0, 150), (440, 0, 200), (0, 0, 5000)], amp: 0.15)
        default:
            return sequence([(523.25, 659.25, 180), (0, 0, 60), (659.25, 783.99, 180), (0, 0, 60), (783.99, 1046.5, 320), (0, 0, 2000)],
                            amp: 0.24)
        }
    }

    private static func sequence(_ parts: [(f1: Double, f2: Double, ms: Int)], amp: Double) -> Data {
        var samples: [Int16] = []
        for p in parts {
            let n = sampleRate * p.ms / 1000
            samples.reserveCapacity(samples.count + n)
            for i in 0..<n {
                if p.f1 == 0 { samples.append(0); continue }
                let t = Double(i) / Double(sampleRate)
                var v = sin(2 * Double.pi * p.f1 * t) + (p.f2 > 0 ? 0.6 * sin(2 * Double.pi * p.f2 * t) : 0)
                v += 0.15 * sin(2 * Double.pi * p.f1 * 2 * t)   // a little warmth
                samples.append(Int16(amp * v / 1.75 * envelope(i, n, rampMs: 12) * Double(Int16.max)))
            }
        }
        return wav(samples)
    }

    private static func envelope(_ i: Int, _ n: Int, rampMs: Int) -> Double {
        let ramp = sampleRate * rampMs / 1000
        if i < ramp { return Double(i) / Double(ramp) }
        if i > n - ramp { return max(0, Double(n - i) / Double(ramp)) }
        return 1
    }

    /// RIFF/WAVE, PCM, mono, 16-bit, little-endian (the same header as the Windows version).
    static func wav(_ samples: [Int16]) -> Data {
        var d = Data(capacity: 44 + samples.count * 2)
        func u32(_ v: UInt32) { withUnsafeBytes(of: v.littleEndian) { d.append(contentsOf: $0) } }
        func u16(_ v: UInt16) { withUnsafeBytes(of: v.littleEndian) { d.append(contentsOf: $0) } }
        let dataBytes = UInt32(samples.count * 2)
        d.append(contentsOf: Array("RIFF".utf8)); u32(36 + dataBytes); d.append(contentsOf: Array("WAVE".utf8))
        d.append(contentsOf: Array("fmt ".utf8)); u32(16); u16(1); u16(1)
        u32(UInt32(sampleRate)); u32(UInt32(sampleRate * 2)); u16(2); u16(16)
        d.append(contentsOf: Array("data".utf8)); u32(dataBytes)
        let le = samples.map { $0.littleEndian }
        le.withUnsafeBytes { d.append(contentsOf: $0) }
        return d
    }
}
