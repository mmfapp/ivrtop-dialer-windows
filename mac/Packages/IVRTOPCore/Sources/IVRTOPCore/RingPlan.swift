import Foundation

/// Where an incoming call rings: the ringer device, and with "Also ring on the headset" (AppSettings.ringOnBothDevices) the
/// call device too, at 60% of the ringer volume (it may be in the user's ears), as on Windows. The call device rings only
/// when the user chose one, it is connected, and it is not the device that rings anyway.
public enum RingPlan {
    public struct Target: Equatable {
        /// A CoreAudio device UID; nil = the system default output.
        public let deviceUID: String?
        /// 0...1.
        public let volume: Double

        public init(deviceUID: String?, volume: Double) {
            self.deviceUID = deviceUID
            self.volume = volume
        }
    }

    public static let headsetVolumeFactor = 0.6

    /// `connectedOutputs`: UIDs of the output devices connected now. `defaultOutput`: the system default output's UID.
    public static func targets(_ s: AppSettings, connectedOutputs: [String], defaultOutput: String?) -> [Target] {
        // A chosen ringer that is gone (unplugged) means the system default until it is back.
        let ringer = s.ringerDeviceUID.flatMap { connectedOutputs.contains($0) ? $0 : nil }
        var result = [Target(deviceUID: ringer, volume: s.ringerVolume)]
        if s.ringOnBothDevices, let call = s.outputDeviceUID, connectedOutputs.contains(call), call != (ringer ?? defaultOutput) {
            result.append(Target(deviceUID: call, volume: s.ringerVolume * headsetVolumeFactor))
        }
        return result
    }
}
