import Foundation

/// Contact photos, the Mac counterpart of windows/src/IVRTOP.Dialer.Core/Infrastructure/ContactPhotoRules.cs (shared cases in
/// contracts/test-vectors/contact-photo.json). A picked image is scaled so its shorter side is `size` pixels, cut to the centred
/// square and stored as a PNG with a random name in the app's photos folder. A contact keeps only that file name, and only
/// such names are ever read or deleted: a name in contacts.json is not trusted to point anywhere else.
public enum ContactPhotoRules {
    public static let size = 256
    public static let maxFileBytes: Int64 = 20 * 1024 * 1024
    /// Larger images are refused before decoding (a 20 MB PNG can expand to gigabytes).
    public static let maxPixels: Int64 = 100_000_000
    /// Longer side / shorter side. A thin strip would scale to an enormous long side.
    public static let maxAspect = 8

    /// Whether a decoded width x height may be imported at all.
    public static func isAcceptable(width: Int, height: Int) -> Bool {
        guard width > 0, height > 0 else { return false }
        return Int64(width) * Int64(height) <= maxPixels && Int64(max(width, height)) <= Int64(min(width, height)) * Int64(maxAspect)
    }

    public static func newFileName() -> String {
        UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased() + ".png"
    }

    /// A bare file name as newFileName() makes it: 32 lowercase hex digits + ".png", no folder part.
    public static func isStoredFileName(_ name: String?) -> Bool {
        guard let name, name.utf8.count == 36, name.hasSuffix(".png") else { return false }
        return name.utf8.prefix(32).allSatisfy { (0x30...0x39).contains($0) || (0x61...0x66).contains($0) }
    }

    /// The size that makes the shorter side exactly `size` (aspect kept, rounded as .NET's Math.Round: to even). Nil when empty.
    public static func scaledSize(width: Int, height: Int) -> (width: Int, height: Int)? {
        guard width > 0, height > 0 else { return nil }
        let shorter = min(width, height)
        func scale(_ side: Int) -> Int {
            side == shorter ? size : max(size, Int((Double(side) * Double(size) / Double(shorter)).rounded(.toNearestOrEven)))
        }
        return (scale(width), scale(height))
    }

    /// The centred square inside a width x height image. Nil when empty.
    public static func centerSquare(width: Int, height: Int) -> (x: Int, y: Int, side: Int)? {
        guard width > 0, height > 0 else { return nil }
        let side = min(width, height)
        return ((width - side) / 2, (height - side) / 2, side)
    }
}
