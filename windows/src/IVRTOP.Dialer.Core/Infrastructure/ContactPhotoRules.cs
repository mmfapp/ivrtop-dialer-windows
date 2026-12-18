using System.Text.RegularExpressions;

namespace IVRTOP.Dialer.Core.Infrastructure;

/// <summary>
/// Contact photos: a picked image is scaled so its shorter side is <see cref="Size"/> pixels, cut to the centred square
/// and stored as a PNG under AppPaths.Photos with a random name. Only such files are ever shown or deleted: a photo path
/// read from the database is not trusted to point anywhere else.
/// </summary>
public static partial class ContactPhotoRules
{
    public const int Size = 256;
    public const long MaxFileBytes = 20L * 1024 * 1024;
    /// <summary>Larger images are refused before decoding (a 20 MB PNG can expand to gigabytes).</summary>
    public const long MaxPixels = 100_000_000;
    /// <summary>Longer side / shorter side. A thin strip would scale to an enormous long side.</summary>
    public const int MaxAspect = 8;

    /// <summary>Whether a decoded width × height may be imported at all.</summary>
    public static bool IsAcceptable(uint width, uint height) =>
        width > 0 && height > 0 && (long)width * height <= MaxPixels && Math.Max(width, height) <= (long)Math.Min(width, height) * MaxAspect;

    [GeneratedRegex("^[0-9a-f]{32}\\.png$")]
    private static partial Regex FileNameRx();

    public static string NewFileName() => Guid.NewGuid().ToString("N") + ".png";

    /// <summary>A bare file name as <see cref="NewFileName"/> makes it (no folder part). Shared vectors: contact-photo.json.</summary>
    public static bool IsStoredFileName(string? name) => name is not null && FileNameRx().IsMatch(name);

    /// <summary>The decode size that makes the shorter side exactly <see cref="Size"/> (aspect kept, at least 1 px).</summary>
    public static (uint Width, uint Height) ScaledSize(uint width, uint height)
    {
        if (width == 0 || height == 0) throw new ArgumentOutOfRangeException(nameof(width), "empty image");
        var shorter = Math.Min(width, height);
        return (Scale(width, shorter), Scale(height, shorter));
    }

    private static uint Scale(uint side, uint shorter) => side == shorter ? Size : (uint)Math.Max(Size, Math.Round((double)side * Size / shorter));

    /// <summary>The centred square inside a width × height image.</summary>
    public static (int X, int Y, int Side) CenterSquare(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "empty image");
        var side = Math.Min(width, height);
        return ((width - side) / 2, (height - side) / 2, side);
    }

    /// <summary>True only for a file directly in <paramref name="photosDir"/> named like <see cref="NewFileName"/>.</summary>
    public static bool IsStoredPhoto(string? path, string photosDir)
    {
        if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
        try
        {
            var full = Path.GetFullPath(path);
            var dir = Path.GetFullPath(photosDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(Path.GetDirectoryName(full), dir, StringComparison.OrdinalIgnoreCase)
                && IsStoredFileName(Path.GetFileName(full));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
