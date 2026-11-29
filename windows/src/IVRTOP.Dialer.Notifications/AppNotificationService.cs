using System.Runtime.InteropServices;
using IVRTOP.Dialer.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace IVRTOP.Dialer.Notifications;

/// <summary>
/// Native Windows App Notifications (toasts) with action buttons.
/// - Works packaged (MSIX) and unpackaged (the Windows App SDK registers a COM activator for us).
/// - Activation arguments are a small whitelist (action, callId, number, page) - never trusted blindly:
///   the App validates them again before acting.
/// - Incoming-call toasts use the IncomingCall scenario (stays on screen, ringing-style).
/// </summary>
public sealed partial class AppNotificationService(ILocalizer loc, ILogger<AppNotificationService> log) : INotificationService
{
    private bool _registered;
    public event EventHandler<IReadOnlyDictionary<string, string>>? Activated;

    public void Initialize()
    {
        if (_registered) return;
        try
        {
            AppNotificationManager.Default.NotificationInvoked += OnInvoked;
            AppNotificationManager.Default.Register();
            _registered = true;
        }
        catch (Exception ex) { log.LogWarning(ex, "App notifications unavailable on this system"); }
    }

    public void Show(AppNotificationRequest r)
    {
        if (!_registered) return;
        try
        {
            var b = new AppNotificationBuilder()
                .AddArgument("kind", r.Kind.ToString())
                .AddText(r.Title, new AppNotificationTextProperties().SetMaxLines(1))
                .AddText(r.Body);
            if (r.Arguments is not null)
                foreach (var (k, v) in r.Arguments) b.AddArgument(k, v);
            if (r.ImagePath is { } img && File.Exists(img))
                b.SetAppLogoOverride(new Uri(img), AppNotificationImageCrop.Circle);

            switch (r.Kind)
            {
                case NotificationKind.IncomingCall:
                    b.SetScenario(AppNotificationScenario.IncomingCall)
                     .AddButton(Button(loc["Toast_Answer"], "answer", r).SetButtonStyle(AppNotificationButtonStyle.Success))
                     .AddButton(Button(loc["Toast_Decline"], "decline", r).SetButtonStyle(AppNotificationButtonStyle.Critical));
                    break;
                case NotificationKind.MissedCall:
                    b.AddButton(Button(loc["Toast_CallBack"], "callback", r))
                     .AddButton(Button(loc["Toast_OpenHistory"], "open-history", r));
                    break;
                case NotificationKind.Voicemail:
                    b.AddButton(Button(loc["Toast_OpenVoicemail"], "open-voicemail", r));
                    break;
                case NotificationKind.AccountDisconnected or NotificationKind.ConnectionError:
                    b.AddButton(Button(loc["Toast_OpenSettings"], "open-accounts", r));
                    break;
                case NotificationKind.UpdateAvailable:
                    b.AddButton(Button(loc["Toast_Update"], "update", r));
                    break;
            }

            var n = b.BuildNotification();
            if (r.Tag is { } tag) { n.Tag = tag; n.Group = r.Kind.ToString(); }
            if (r.Kind == NotificationKind.IncomingCall) n.Expiration = DateTimeOffset.Now.AddMinutes(2);
            AppNotificationManager.Default.Show(n);
        }
        catch (Exception ex) { log.LogWarning(ex, "Failed to show notification {Kind}", r.Kind); }
    }

    public async void Remove(string tag)
    {
        if (!_registered) return;
        try { await AppNotificationManager.Default.RemoveByTagAsync(tag); } catch { }
    }

    public void Unregister()
    {
        if (!_registered) return;
        try { AppNotificationManager.Default.Unregister(); } catch { }
        _registered = false;
    }

    /// <summary>Windows Focus Assist / "Do not disturb" / presentation mode / full-screen app.</summary>
    public bool IsSystemDoNotDisturbActive()
    {
        try
        {
            if (SHQueryUserNotificationState(out var state) != 0) return false;
            // 2 = BUSY (full screen), 3 = RUNNING_D3D_FULL_SCREEN, 4 = PRESENTATION_MODE, 6 = QUIET_TIME
            return state is 2 or 3 or 4 or 6;
        }
        catch { return false; }
    }

    private static AppNotificationButton Button(string text, string action, AppNotificationRequest r)
    {
        var btn = new AppNotificationButton(text).AddArgument("action", action);
        if (r.Arguments is not null)
            foreach (var (k, v) in r.Arguments.Where(kv => kv.Key is "callId" or "number" or "accountId"))
                btn.AddArgument(k, v);
        return btn;
    }

    private void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        var allowed = new HashSet<string> { "kind", "action", "callId", "number", "accountId", "page" };
        var dict = args.Arguments.Where(kv => allowed.Contains(kv.Key) && kv.Value.Length <= 128)
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        Activated?.Invoke(this, dict);
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);
}
