using Microsoft.Win32;

namespace IVRTOP.Dialer.Integrations.ClickToCall;

/// <summary>
/// Per-user (HKCU, no admin) registration of URI handlers for the unpackaged/EXE build.
/// The MSIX build declares the same protocols in Package.appxmanifest instead.
///
/// Windows does NOT let apps silently become the default handler for tel:/sip:/callto: (hash-protected
/// UserChoice). We register as a *capable* handler (RegisteredApplications + Capabilities\URLAssociations)
/// and then open Settings → Default apps so the USER chooses. ivrtop-dialer:// is ours and is registered directly.
/// </summary>
public static class ProtocolRegistration
{
    private const string AppKey = @"Software\IVRTOP\Dialer\Capabilities";
    private const string ProgIdPrefix = "IVRTOP.Dialer.";
    public static readonly string[] HandledSchemes = ["tel", "sip", "sips", "callto"];

    public static void RegisterForCurrentUser(string exePath)
    {
        var command = $"\"{exePath}\" --uri \"%1\"";

        // Own scheme
        using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\ivrtop-dialer"))
        {
            k.SetValue("", "URL:IVRTOP Dialer");
            k.SetValue("URL Protocol", "");
            using var icon = k.CreateSubKey("DefaultIcon");
            icon.SetValue("", $"\"{exePath}\",0");
            using var cmd = k.CreateSubKey(@"shell\open\command");
            cmd.SetValue("", command);
        }

        // ProgIDs for standard schemes (used only if the user selects us as default)
        foreach (var scheme in HandledSchemes)
        {
            using var p = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgIdPrefix}{scheme}");
            p.SetValue("", $"IVRTOP Dialer {scheme}: link");
            p.SetValue("URL Protocol", "");
            using var icon = p.CreateSubKey("DefaultIcon");
            icon.SetValue("", $"\"{exePath}\",0");
            using var cmd = p.CreateSubKey(@"shell\open\command");
            cmd.SetValue("", command);
        }

        // Capabilities → appears in Settings > Apps > Default apps
        using (var cap = Registry.CurrentUser.CreateSubKey(AppKey))
        {
            cap.SetValue("ApplicationName", "IVRTOP Dialer");
            cap.SetValue("ApplicationDescription", "חייגן השיחות של אהבת ישראל");
            cap.SetValue("ApplicationIcon", $"\"{exePath}\",0");
            using var urls = cap.CreateSubKey("URLAssociations");
            foreach (var scheme in HandledSchemes) urls.SetValue(scheme, $"{ProgIdPrefix}{scheme}");
        }
        using (var reg = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            reg.SetValue("IVRTOP Dialer", AppKey);
    }

    public static void UnregisterForCurrentUser()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\ivrtop-dialer", false);
        foreach (var scheme in HandledSchemes) Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{ProgIdPrefix}{scheme}", false);
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\IVRTOP\Dialer", false);
        using var reg = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true);
        reg?.DeleteValue("IVRTOP Dialer", false);
    }

    /// <summary>Opens the Default Apps page filtered to this app - the user makes the choice.</summary>
    public static Uri DefaultAppsSettingsUri => new("ms-settings:defaultapps?registeredAppUser=IVRTOP%20Dialer");

    /// <summary>Run-at-logon (per user). Starts hidden in the tray with --background.</summary>
    public static void SetStartWithWindows(bool enabled, string exePath)
    {
        using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled) run.SetValue("IVRTOP Dialer", $"\"{exePath}\" --background");
        else run.DeleteValue("IVRTOP Dialer", false);
    }
}
