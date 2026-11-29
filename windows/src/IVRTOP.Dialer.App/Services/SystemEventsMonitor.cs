using IVRTOP.Dialer.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Windows.Networking.Connectivity;

namespace IVRTOP.Dialer.App.Services;

/// <summary>
/// Keeps the SIP stack healthy across real-world desktop events:
///  - network changes (Wi-Fi ↔ Ethernet, VPN up/down, IP change, link loss/return) → debounced
///    pjsua_handle_ip_change + re-registration
///  - resume from Sleep / Hibernate → refresh transports and re-register (the old NAT bindings are gone)
///  - session lock/unlock → logged; registration keeps running (calls can still arrive)
/// No Windows Service is used: when the PC sleeps, the PBX (forking / voicemail / mobile app) handles calls.
/// </summary>
public sealed class SystemEventsMonitor(IRegistrationManager registration, ILogger<SystemEventsMonitor> log) : IDisposable
{
    private CancellationTokenSource? _debounce;
    private string _lastSignature = "";

    public void Start()
    {
        _lastSignature = NetworkSignature();
        NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    private void OnNetworkStatusChanged(object? sender)
    {
        var sig = NetworkSignature();
        if (sig == _lastSignature) return;
        log.LogInformation("Network changed: {Old} → {New}", _lastSignature, sig);
        _lastSignature = sig;
        Debounced(TimeSpan.FromSeconds(2), registration.OnNetworkChangedAsync);
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        log.LogInformation("Power mode: {Mode}", e.Mode);
        if (e.Mode == PowerModes.Resume)
            Debounced(TimeSpan.FromSeconds(3), registration.OnResumeFromSleepAsync); // let Wi-Fi/DHCP settle
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e) => log.LogInformation("Session: {Reason}", e.Reason);

    private void Debounced(TimeSpan delay, Func<Task> action)
    {
        _debounce?.Cancel();
        var cts = _debounce = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(delay, cts.Token); await action(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { log.LogWarning(ex, "Network recovery action failed"); }
        });
    }

    /// <summary>Identity of the active connection: profile + level + adapter. Changes on Wi-Fi/LAN/VPN switches.</summary>
    private static string NetworkSignature()
    {
        try
        {
            var p = NetworkInformation.GetInternetConnectionProfile();
            if (p is null) return "offline";
            return $"{p.ProfileName}|{p.GetNetworkConnectivityLevel()}|{p.NetworkAdapter?.NetworkAdapterId}|{p.IsWlanConnectionProfile}";
        }
        catch { return "unknown"; }
    }

    public void Dispose()
    {
        NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
    }
}

/// <summary>Periodic background work: DND expiry, update checks.</summary>
public sealed class BackgroundSync(IUpdateService updates, ISettingsStore settings, INotificationService notifications,
    ILocalizer loc, ILogger<BackgroundSync> log) : IDisposable
{
    private Timer? _timer;
    private int _tick;

    public void Start() => _timer = new Timer(async _ => await TickAsync(), null, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1));

    private async Task TickAsync()
    {
        _tick++;
        try
        {
            var dnd = settings.Current.Dnd;
            if (dnd.ManualOn && dnd.Until is { } until && until <= DateTimeOffset.UtcNow)
                await settings.SaveAsync(s => { s.Dnd.ManualOn = false; s.Dnd.Until = null; });

            if (_tick % 360 == 1 && updates.IsSupported)
            {
                var info = await updates.CheckAsync();
                if (info is not null)
                    notifications.Show(new AppNotificationRequest(NotificationKind.UpdateAvailable, loc["Notify_UpdateAvailable"], info.Version, Tag: "update"));
            }
        }
        catch (Exception ex) { log.LogDebug(ex, "Background tick failed"); }
    }

    public void Dispose() => _timer?.Dispose();
}
