using System.Globalization;
using IVRTOP.Dialer.Core.Infrastructure;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace IVRTOP.Dialer.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value is true ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, string language) => value is Visibility.Visible;
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, string language) => value is Visibility.Collapsed;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, string language) => value is not true;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value is null ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}

public sealed class EmptyStringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}

public sealed class RegistrationStateToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is RegistrationState s ? BrushFor(s) : Application.Current.Resources["StatusOfflineBrush"];

    /// <summary>Static form for x:Bind function bindings (converters are not usable from x:Bind inside a Window).</summary>
    public static Brush BrushFor(RegistrationState state)
    {
        var key = state switch
        {
            RegistrationState.Registered => "StatusOnlineBrush",
            RegistrationState.Registering or RegistrationState.Resolving => "StatusConnectingBrush",
            RegistrationState.AuthFailed or RegistrationState.Failed or RegistrationState.Revoked => "StatusErrorBrush",
            _ => "StatusOfflineBrush",
        };
        return (Brush)Application.Current.Resources[key];
    }
    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}

/// <summary>A stored contact photo path → image for PersonPicture.ProfilePicture; anything else (no photo, a path outside
/// AppPaths.Photos, a missing file) → null, so the initials show.</summary>
public sealed class PhotoPathToImageConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language) => Image(value as string);

    public static Microsoft.UI.Xaml.Media.Imaging.BitmapImage? Image(string? path) =>
        ContactPhotoRules.IsStoredPhoto(path, Security.AppPaths.Photos) && File.Exists(path)
            ? new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path!)) { DecodePixelWidth = ContactPhotoRules.Size }
            : null;

    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}

public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => Brush(value as string);

    public static SolidColorBrush Brush(string? hex)
    {
        if (hex is { Length: 7 } h && h[0] == '#' && uint.TryParse(h[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return new SolidColorBrush(ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        return new SolidColorBrush(Colors.Gray);
    }
    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}

public sealed class DurationConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value is TimeSpan t ? Format(t) : "";
    public static string Format(TimeSpan t) => t == TimeSpan.Zero ? "" : t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : t.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}

public sealed class PhoneDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => PhoneNumberNormalizer.FormatForDisplay(value as string ?? "");
    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}

public sealed class CallOutcomeToGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value switch
    {
        CallOutcome.Missed => "",
        CallOutcome.Blocked => "",
        CallOutcome.Rejected or CallOutcome.Busy => "",
        CallOutcome.Failed or CallOutcome.NoAnswer => "",
        _ => "",
    };
    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}

public sealed class CallOutcomeToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value switch
    {
        CallOutcome.Missed or CallOutcome.Failed or CallOutcome.Blocked => Application.Current.Resources["HangupRedBrush"],
        _ => Application.Current.Resources["TextFillColorSecondaryBrush"],
    };
    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}

/// <summary>Israeli format: today → HH:mm, this week → weekday + time, else dd/MM/yyyy HH:mm.</summary>
public sealed class IsraeliDateTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not DateTimeOffset d) return "";
        var local = d.ToLocalTime();
        var culture = CultureInfo.CurrentUICulture;
        var today = DateTime.Today;
        if (local.Date == today) return local.ToString("HH:mm", culture);
        if (local.Date == today.AddDays(-1)) return (culture.Name.StartsWith("he", StringComparison.Ordinal) ? "אתמול " : "Yesterday ") + local.ToString("HH:mm", culture);
        if (local.Date > today.AddDays(-7)) return local.ToString("dddd HH:mm", culture);
        return local.ToString("dd/MM/yyyy HH:mm", culture);
    }
    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}
