import Foundation

/// Call recording file names, as Windows' CallManager.FinalizeRecording:
/// "yyyy-MM-dd_HH-mm-ss_in|out_<number>.wav", the number reduced to letters and digits (no path characters can get in).
public enum RecordingName {
    public static func make(number: String, direction: CallDirection, at date: Date, timeZone: TimeZone = .current) -> String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.calendar = Calendar(identifier: .gregorian)
        f.timeZone = timeZone
        f.dateFormat = "yyyy-MM-dd_HH-mm-ss"
        let safe = String(String.UnicodeScalarView(number.unicodeScalars.filter {
            CharacterSet.alphanumerics.contains($0) && $0.isASCII
        }))
        return "\(f.string(from: date))_\(direction == .incoming ? "in" : "out")_\(safe).wav"
    }

    /// A name not yet used in `folder`: "…_2.wav", "…_3.wav" after the first (Windows does not overwrite either).
    public static func unique(_ name: String, in folder: URL, exists: (URL) -> Bool) -> URL {
        var url = folder.appendingPathComponent(name)
        let stem = (name as NSString).deletingPathExtension
        var n = 2
        while exists(url) {
            url = folder.appendingPathComponent("\(stem)_\(n).wav")
            n += 1
        }
        return url
    }
}
