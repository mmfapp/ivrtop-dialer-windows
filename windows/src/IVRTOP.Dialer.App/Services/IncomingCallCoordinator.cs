using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Calls;
using IVRTOP.Dialer.Core.Events;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.App.Services;

/// <summary>
/// Presents incoming calls with ONE surface: the Windows toast with Answer / Decline, or - when toasts are
/// turned off in settings or Focus Assist would suppress them - the branded popup window (never steals focus).
/// Also missed-call / voicemail / account notifications. Ringing follows the app DND policy.
/// Note: Windows does not allow bypassing the lock screen - on a locked PC the user sees the toast
/// (if their lock-screen notification settings allow) and hears the ringer.
/// </summary>
public sealed class IncomingCallCoordinator(
    ICallManager calls,
    IRegistrationManager registration,
    ISipAccountManager accounts,
    INotificationService notifications,
    ISettingsStore settings,
    IAppEventHub events,
    IUiDispatcher ui,
    WindowManager windows,
    ILocalizer loc)
{
    private readonly Dictionary<Guid, int> _lastVoicemail = [];

    public void Start()
    {
        calls.IncomingCall += (_, s) => ui.Post(() => OnIncoming(s));
        calls.CallUpdated += (_, s) => ui.Post(() => { if (s.State != CallState.IncomingRinging) Dismiss(s); });
        calls.CallRemoved += (_, s) => ui.Post(() => OnEnded(s));
        registration.StatusChanged += (_, st) => ui.Post(() => OnRegistration(st));
        events.Published += (_, e) =>
        {
            if (e.Name == AppEventNames.AccountDisconnected)
                ui.Post(() => notifications.Show(new AppNotificationRequest(NotificationKind.AccountDisconnected, loc["Notify_AccountDisconnected"],
                    e.Data.GetValueOrDefault("account") ?? "", Tag: "acc-" + e.Data.GetValueOrDefault("accountId"))));
            else if (e.Name == AppEventNames.AccountRegistered)
                notifications.Remove("acc-" + e.Data.GetValueOrDefault("accountId"));
        };
    }

    private void OnIncoming(CallSession s)
    {
        // One presentation only: the Windows notification (Answer / Decline). The branded popup window is the
        // fallback when the user turned the toast off, or Focus Assist / DND would hide it.
        if (!settings.Current.UseAppNotificationsForIncoming || notifications.IsSystemDoNotDisturbActive())
        {
            windows.ShowIncoming(s);
        }
        else
        {
            var acc = accounts.Find(s.AccountId);
            notifications.Show(new AppNotificationRequest(
                NotificationKind.IncomingCall,
                s.Title,
                $"{PhoneNumberNormalizer.FormatForDisplay(s.RemoteNumber)} · {acc?.DisplayName}",
                Tag: "call-" + s.Id.ToString("N")[..16],
                Arguments: new Dictionary<string, string> { ["callId"] = s.Id.ToString(), ["number"] = s.RemoteNumber },
                ImagePath: s.ContactPhotoPath));
        }
    }

    private void Dismiss(CallSession s)
    {
        windows.CloseIncoming(s.Id);
        notifications.Remove("call-" + s.Id.ToString("N")[..16]);
    }

    private void OnEnded(CallSession s)
    {
        Dismiss(s);
        if (s.Direction == CallDirection.Incoming && s.Outcome == CallOutcome.Missed)
        {
            notifications.Show(new AppNotificationRequest(
                NotificationKind.MissedCall,
                loc["Notify_MissedCall"],
                $"{s.Title} · {s.CreatedAt.ToLocalTime():HH:mm}",
                Tag: "missed-" + s.Id.ToString("N")[..16],
                Arguments: new Dictionary<string, string> { ["number"] = s.RemoteNumber }));
        }
    }

    private void OnRegistration(AccountStatus st)
    {
        _lastVoicemail.TryGetValue(st.AccountId, out var prev);
        if (st.UnreadVoicemails > prev)
            notifications.Show(new AppNotificationRequest(NotificationKind.Voicemail, loc["Notify_Voicemail"],
                loc.Format("Notify_VoicemailBody", st.UnreadVoicemails), Tag: "vm-" + st.AccountId.ToString("N")[..16]));
        _lastVoicemail[st.AccountId] = st.UnreadVoicemails;
    }
}
