import AppKit
import AVFoundation
import IVRTOPCore

/// Plays the ringtone in a loop while a call rings: the app's own synthesized tones (ToneSynth), the same as on Windows.
/// Uses the default output device for now; a separate ringer device comes with the audio settings (TODO.md).
@MainActor
final class Ringer {
    private var player: AVAudioPlayer?
    private var cache: [String: Data] = [:]

    func start(_ id: String = "default") {
        stop()
        let data = cache[id] ?? ToneSynth.ringtone(id)
        cache[id] = data
        do {
            let p = try AVAudioPlayer(data: data, fileTypeHint: AVFileType.wav.rawValue)
            p.numberOfLoops = -1
            p.prepareToPlay()
            p.play()
            player = p
        } catch {
            AppLog.warning("ringtone did not play: \(error.localizedDescription)")
            NSSound.beep()
        }
    }

    func stop() {
        player?.stop()
        player = nil
    }
}
