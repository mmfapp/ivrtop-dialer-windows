using IVRTOP.Dialer.Core.Infrastructure;
using IVRTOP.Dialer.Security;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace IVRTOP.Dialer.App.Services;

/// <summary>Turns a picked image into a stored contact photo (ContactPhotoRules): scaled, centre-cropped to a square,
/// re-encoded as PNG (no EXIF or other metadata is kept) under AppPaths.Photos.</summary>
public static class ContactPhotoService
{
    public sealed class PhotoException(string reason) : Exception(reason);

    /// <summary>Returns the stored file's path. Throws <see cref="PhotoException"/> with "too-large" or "unreadable".</summary>
    public static async Task<string> ImportAsync(StorageFile file)
    {
        var props = await file.GetBasicPropertiesAsync();
        if (props.Size > (ulong)ContactPhotoRules.MaxFileBytes) throw new PhotoException("too-large");

        byte[] pixels;
        int width, height;
        try
        {
            using IRandomAccessStream input = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(input);
            if (!ContactPhotoRules.IsAcceptable(decoder.PixelWidth, decoder.PixelHeight))
                throw new PhotoException((long)decoder.PixelWidth * decoder.PixelHeight > ContactPhotoRules.MaxPixels ? "too-large" : "unreadable");
            // The scale is the same on both axes, so it does not matter that the EXIF rotation is applied after it.
            var (sw, sh) = ContactPhotoRules.ScaledSize(decoder.PixelWidth, decoder.PixelHeight);
            var transform = new BitmapTransform { ScaledWidth = sw, ScaledHeight = sh, InterpolationMode = BitmapInterpolationMode.Fant };
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            pixels = data.DetachPixelData();
            var rotated = decoder.OrientedPixelWidth != decoder.PixelWidth;
            (width, height) = rotated ? ((int)sh, (int)sw) : ((int)sw, (int)sh);
            if (pixels.Length != width * height * 4) throw new PhotoException("unreadable");
        }
        catch (PhotoException) { throw; }
        catch (Exception) { throw new PhotoException("unreadable"); }

        var (x, y, side) = ContactPhotoRules.CenterSquare(width, height);
        var square = new byte[side * side * 4];
        for (var row = 0; row < side; row++)
            System.Buffer.BlockCopy(pixels, ((y + row) * width + x) * 4, square, row * side * 4, side * 4);

        var path = Path.Combine(AppPaths.Photos, ContactPhotoRules.NewFileName());
        try
        {
            using (var output = new InMemoryRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)side, (uint)side, 96, 96, square);
                await encoder.FlushAsync();
                output.Seek(0);
                await using var fs = File.Create(path);
                await output.AsStreamForRead().CopyToAsync(fs);
            }
            return path;
        }
        catch (Exception)
        {
            Delete(path);
            throw new PhotoException("unreadable");
        }
    }

    /// <summary>Deletes a stored photo; any other path is left alone.</summary>
    public static void Delete(string? path)
    {
        if (!ContactPhotoRules.IsStoredPhoto(path, AppPaths.Photos)) return;
        try { File.Delete(path!); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
