import AppKit
import ImageIO
import IVRTOPCore
import UniformTypeIdentifiers

/// Contact photos on disk, the Mac counterpart of windows/src/IVRTOP.Dialer.App/Services/ContactPhotoService.cs.
/// A picked picture is decoded with its EXIF rotation applied, scaled so its shorter side is 256 px, cut to the centred square
/// and written as a new PNG (no metadata) with a random name under Application Support/IVRTOP Dialer/photos. The original is
/// not copied. Only names that ContactPhotoRules.isStoredFileName accepts are ever read or deleted.
enum ContactPhotos {
    enum Failure: Error {
        case tooLarge, unreadable
    }

    static var folder: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        return base.appendingPathComponent("IVRTOP Dialer", isDirectory: true).appendingPathComponent("photos", isDirectory: true)
    }

    /// The stored file of a photo name, or nil for nil / a name the app did not make.
    static func url(_ name: String?) -> URL? {
        guard let name, ContactPhotoRules.isStoredFileName(name) else { return nil }
        return folder.appendingPathComponent(name, isDirectory: false)
    }

    private static let cache = NSCache<NSString, NSImage>()

    /// The picture for a stored photo name (cached: a name is never reused for other pixels).
    static func image(_ name: String?) -> NSImage? {
        guard let name, let url = url(name) else { return nil }
        if let hit = cache.object(forKey: name as NSString) { return hit }
        guard let img = NSImage(contentsOf: url) else { return nil }
        cache.setObject(img, forKey: name as NSString)
        return img
    }

    static func delete(_ name: String?) {
        guard let name, let url = url(name) else { return }
        cache.removeObject(forKey: name as NSString)
        try? FileManager.default.removeItem(at: url)
    }

    /// Reads the picked file and stores the square photo. Returns the new file name. Call it off the main thread.
    static func importPhoto(from source: URL) throws -> String {
        let access = source.startAccessingSecurityScopedResource()
        defer { if access { source.stopAccessingSecurityScopedResource() } }

        if let bytes = try? source.resourceValues(forKeys: [.fileSizeKey]).fileSize, Int64(bytes) > ContactPhotoRules.maxFileBytes {
            throw Failure.tooLarge
        }
        guard let src = CGImageSourceCreateWithURL(source as CFURL, [kCGImageSourceShouldCache: false] as CFDictionary),
              CGImageSourceGetCount(src) > 0,
              let props = CGImageSourceCopyPropertiesAtIndex(src, 0, nil) as? [CFString: Any],
              let w = (props[kCGImagePropertyPixelWidth] as? NSNumber)?.intValue,
              let h = (props[kCGImagePropertyPixelHeight] as? NSNumber)?.intValue else { throw Failure.unreadable }
        // Checked from the header, before any pixel is decoded.
        guard ContactPhotoRules.isAcceptable(width: w, height: h) else {
            throw w > 0 && h > 0 && Int64(w) * Int64(h) > ContactPhotoRules.maxPixels ? Failure.tooLarge : Failure.unreadable
        }
        // EXIF orientations 5-8 turn the picture a quarter: its shown width is the stored height.
        let orientation = (props[kCGImagePropertyOrientation] as? NSNumber)?.intValue ?? 1
        let (shownW, shownH) = (5...8).contains(orientation) ? (h, w) : (w, h)
        guard let scaled = ContactPhotoRules.scaledSize(width: shownW, height: shownH) else { throw Failure.unreadable }

        // ImageIO decodes straight to the scaled size (JPEG subsampling: the full picture is never in memory) and applies the
        // rotation. It may round a side by a pixel, so the square is drawn into an exact 256 x 256 canvas below.
        let opts: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true,
            kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceShouldCacheImmediately: true,
            kCGImageSourceThumbnailMaxPixelSize: max(scaled.width, scaled.height),
        ]
        guard let thumb = CGImageSourceCreateThumbnailAtIndex(src, 0, opts as CFDictionary),
              let sq = ContactPhotoRules.centerSquare(width: thumb.width, height: thumb.height),
              let crop = thumb.cropping(to: CGRect(x: sq.x, y: sq.y, width: sq.side, height: sq.side)) else { throw Failure.unreadable }

        let side = ContactPhotoRules.size
        guard let space = CGColorSpace(name: CGColorSpace.sRGB),
              let ctx = CGContext(data: nil, width: side, height: side, bitsPerComponent: 8, bytesPerRow: 0, space: space,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { throw Failure.unreadable }
        ctx.interpolationQuality = .high
        ctx.draw(crop, in: CGRect(x: 0, y: 0, width: side, height: side))
        guard let out = ctx.makeImage() else { throw Failure.unreadable }

        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let name = ContactPhotoRules.newFileName()
        let dest = folder.appendingPathComponent(name, isDirectory: false)
        guard let writer = CGImageDestinationCreateWithURL(dest as CFURL, UTType.png.identifier as CFString, 1, nil) else {
            throw Failure.unreadable
        }
        CGImageDestinationAddImage(writer, out, nil)
        guard CGImageDestinationFinalize(writer) else {
            try? FileManager.default.removeItem(at: dest)
            throw Failure.unreadable
        }
        return name
    }
}
