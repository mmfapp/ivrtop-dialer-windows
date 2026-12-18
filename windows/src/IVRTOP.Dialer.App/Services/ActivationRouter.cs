using IVRTOP.Dialer.App.ViewModels;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Activation;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Windows.ApplicationModel.DataTransfer;

namespace IVRTOP.Dialer.App.Services;

/// <summary>
/// Single place where external requests turn into UI actions: links (ivrtop-dialer://, tel:, sip:,
/// callto:), second launches, tray menu, global hotkeys and toast buttons.
/// A link NEVER places a call by itself: it pre-fills the dialer and the user presses "Call".
/// </summary>
public sealed class ActivationRouter(
    WindowManager windows,
    DialerViewModel dialer,
    ShellViewModel shell,
    ICallManager calls,
    IRegistrationManager registration,
    INotificationService notifications,
    ISettingsStore settings,
    ILogger<ActivationRouter> log)
{
    private bool _toastHooked;

    public async Task HandleAsync(ActivationRequest r)
    {
        if (!_toastHooked) { notifications.Activated += (_, a) => App.Services.GetRequiredService<IUiDispatcher>().Post(async () => await HandleToastAsync(a)); _toastHooked = true; }

        switch (r.Kind)
        {
            case ActivationKind.Setup:
                log.LogInformation("Setup link received");
                windows.ShowMain("setup").ShowSetupLink(r.Parameters); // user confirms before anything is saved
                break;

            case ActivationKind.Dial:
                var number = r.Get("number")!;
                ShowDialerWith(number, Guid.TryParse(r.Get("account"), out var acc) ? acc : null, r.Source);
                break;

            case ActivationKind.ShowContact:
                windows.ShowMain("contacts")?.SearchContacts(r.Get("number")!);
                break;

            case ActivationKind.Invalid:
                log.LogWarning("Rejected activation: {Reason}", r.Get("reason"));
                windows.ShowMain();
                break;

            case ActivationKind.OpenMain:
                windows.ShowMain();
                break;
        }
    }

    public void ShowDialerWith(string number, Guid? accountId, string? source)
    {
        dialer.Prefill(number, accountId, source);
        if (settings.Current.StartInCompactMode && !windows.IsMainVisible) windows.ShowCompact();
        else windows.ShowMain("dialer");
    }

    public async Task HandleTrayCommandAsync(string cmd)
    {
        switch (cmd)
        {
            case "open": windows.ShowMain(); break; // tray click / "Open dialer" always brings the window up
            case "new-call": windows.ShowMain("dialer"); break;
            case "history": windows.ShowMain("history"); break;
            case "contacts": windows.ShowMain("contacts"); break;
            case "accounts": windows.ShowMain("accounts"); break;
            case "settings": windows.ShowMain("settings"); break;
            case "toggle-dnd": await shell.SetDndAsync(!shell.IsDnd, null); break;
            case "reconnect": await registration.ReconnectAsync(); break;
            case "exit": await App.Current!.ExitAsync(); break;

            case "hotkey:open-dialer": windows.ShowMain("dialer"); break;
            case "hotkey:dial-clipboard": await DialFromClipboardAsync(); break;
            case "hotkey:answer":
                if (calls.Calls.FirstOrDefault(c => c.State == CallState.IncomingRinging) is { } ring) await calls.AnswerAsync(ring.Id);
                break;
            case "hotkey:hangup":
                if (calls.FocusedCall is { } f) await calls.HangupAsync(f.Id);
                break;
            case "hotkey:toggle-mute":
                if (calls.FocusedCall is { IsLive: true } m) await calls.SetMuteAsync(m.Id, !m.IsMuted);
                break;
            case "hotkey:toggle-dnd": await shell.SetDndAsync(!shell.IsDnd, null); break;
        }
    }

    /// <summary>
    /// Reads the clipboard ONLY when the user presses the hotkey (no background clipboard monitoring),
    /// normalizes it and pre-fills the dialer.
    /// </summary>
    private async Task DialFromClipboardAsync()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text)) { windows.ShowMain("dialer"); return; }
            var text = await content.GetTextAsync();
            var t = PhoneNumberNormalizer.Parse(text.Length > 200 ? text[..200] : text);
            if (t.Kind is DialTargetKind.Empty or DialTargetKind.Invalid) { windows.ShowMain("dialer"); return; }
            ShowDialerWith(t.Value, null, "clipboard");
        }
        catch (Exception ex) { log.LogInformation("Clipboard read failed: {Error}", ex.Message); }
    }

    private async Task HandleToastAsync(IReadOnlyDictionary<string, string> args)
    {
        args.TryGetValue("action", out var action);
        if (!Guid.TryParse(args.GetValueOrDefault("callId"), out var callId)) callId = Guid.Empty;   // answer/decline need it
        switch (action)
        {
            case "answer" when callId != Guid.Empty: await calls.AnswerAsync(callId); windows.ShowMain(); break;
            case "decline" when callId != Guid.Empty: await calls.RejectAsync(callId); break;
            case "callback" when args.GetValueOrDefault("number") is { Length: > 0 } n: ShowDialerWith(n, null, "toast"); break;
            case "open-history": windows.ShowMain("history"); break;
            case "open-voicemail": windows.ShowMain("voicemail"); break;
            case "open-accounts": windows.ShowMain("accounts"); break;
            case "update": windows.ShowMain("settings"); break;
            default: windows.ShowMain(); break;
        }
    }
}
