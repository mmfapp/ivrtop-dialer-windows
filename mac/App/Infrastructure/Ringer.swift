import AppKit
import AVFoundation
import IVRTOPCore

/// The app's own sounds, synthesized by ToneSynth (the same as on Windows): the ringtone, looped while a call rings, on its
/// own device (e.g. the speakers while calls use a headset) and optionally on the headset too, and the local keypad tones.
@MainActor
final class Ringer {
    private var player: AVAudioPlayer?
    private var second: AVAudioPlayer?   // "Also ring on the headset"
    private var keyPlayer: AVAudioPlayer?
    private var cache: [String: Data] = [:]

    /// Rings until stop(). `deviceUID` nil = the system default output.
    func start(ringtone: String, deviceUID: String?, volume: Double) {
        play(ringtone: ringtone, deviceUID: deviceUID, volume: volume, loops: -1)
    }

    /// Rings on each target (RingPlan) until stop(), the players started together (no echo between the devices).
    func start(ringtone: String, targets: [RingPlan.Target]) {
        stop()
        let id = "ring-\(ringtone)"
        let data = cache[id] ?? ToneSynth.ringtone(ringtone)
        cache[id] = data
        let players = targets.prefix(2).compactMap { makePlayer(data, deviceUID: $0.deviceUID, volume: $0.volume) }
        guard let first = players.first else {
            NSSound.beep()
            return
        }
        for p in players {
            p.numberOfLoops = -1
            p.play(atTime: p.deviceCurrentTime + 0.05)
        }
        player = first
        second = players.count > 1 ? players[1] : nil
    }

    /// One period of the ringtone, for the "Test ringer" button.
    func test(ringtone: String, deviceUID: String?, volume: Double) {
        play(ringtone: ringtone, deviceUID: deviceUID, volume: volume, loops: 0)
    }

    func stop() {
        player?.stop()
        player = nil
        second?.stop()
        second = nil
    }

    func keyTone(_ key: Character, deviceUID: String?) {
        let id = "key-\(key)"
        let data = cache[id] ?? ToneSynth.keypadTone(key)
        guard !data.isEmpty else { return }
        cache[id] = data
        keyPlayer?.stop()
        keyPlayer = makePlayer(data, deviceUID: deviceUID, volume: 0.6)
        keyPlayer?.play()
    }

    private func play(ringtone: String, deviceUID: String?, volume: Double, loops: Int) {
        stop()
        let id = "ring-\(ringtone)"
        let data = cache[id] ?? ToneSynth.ringtone(ringtone)
        cache[id] = data
        guard let p = makePlayer(data, deviceUID: deviceUID, volume: volume) else {
            NSSound.beep()
            return
        }
        p.numberOfLoops = loops
        p.play()
        player = p
    }

    private func makePlayer(_ data: Data, deviceUID: String?, volume: Double) -> AVAudioPlayer? {
        do {
            let p = try AVAudioPlayer(data: data, fileTypeHint: AVFileType.wav.rawValue)
            // A device that is gone (unplugged headset) falls back to the default output.
            if let deviceUID, AudioDevices.all().contains(where: { $0.uid == deviceUID && $0.hasOutput }) {
                p.currentDevice = deviceUID
            }
            p.volume = Float(min(max(volume, 0), 1))
            p.prepareToPlay()
            return p
        } catch {
            AppLog.warning("sound did not play: \(error.localizedDescription)")
            return nil
        }
    }
}
