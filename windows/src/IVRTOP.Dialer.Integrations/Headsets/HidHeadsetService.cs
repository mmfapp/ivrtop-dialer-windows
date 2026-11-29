using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Calls;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.Logging;
using Windows.Devices.Enumeration;
using Windows.Devices.HumanInterfaceDevice;

namespace IVRTOP.Dialer.Integrations.Headsets;

/// <summary>
/// Vendor-neutral headset call control via the USB HID Telephony usage page (0x0B), which Jabra, Poly,
/// EPOS, Yealink, Logitech and most UC-certified headsets implement:
///   input  0x0B/0x20 Hook Switch, 0x0B/0x2F Phone Mute, 0x0B/0x21 Flash, 0x0B/0x24 Redial
///   output 0x08/0x17 Off-Hook LED, 0x08/0x09 Mute LED, 0x08/0x18 Ring LED
/// Optional: disabled by setting, and every failure is non-fatal. Vendor SDKs (Jabra/Poly) can be added
/// behind the same service later without becoming mandatory dependencies.
/// NOTE: Behaviour differs per model (toggle vs. absolute hook switch); validated only with real devices.
/// </summary>
public sealed class HidHeadsetService(ICallManager calls, ISettingsStore settings, ILogger<HidHeadsetService> log) : IDisposable
{
    private const ushort TelephonyPage = 0x0B, LedPage = 0x08;
    private const ushort UsageHeadset = 0x05, UsageHookSwitch = 0x20, UsageMute = 0x2F;
    private const ushort LedOffHook = 0x17, LedMute = 0x09, LedRing = 0x18;

    private DeviceWatcher? _watcher;
    private readonly Dictionary<string, HidDevice> _devices = [];
    private readonly Dictionary<string, (bool Hook, bool Mute)> _lastInput = [];

    public IReadOnlyCollection<string> ConnectedHeadsets { get { lock (_devices) return _devices.Values.Select(d => $"{d.VendorId:X4}:{d.ProductId:X4}").ToArray(); } }

    public void Start()
    {
        if (!settings.Current.HeadsetIntegrationEnabled) return;
        var selector = HidDevice.GetDeviceSelector(TelephonyPage, UsageHeadset);
        _watcher = DeviceInformation.CreateWatcher(selector);
        _watcher.Added += async (_, info) => await OpenAsync(info);
        _watcher.Removed += (_, upd) => { lock (_devices) { if (_devices.Remove(upd.Id, out var d)) d.Dispose(); } };
        _watcher.Start();
        calls.CallAdded += (_, _) => SyncLeds();
        calls.CallUpdated += (_, _) => SyncLeds();
        calls.CallRemoved += (_, _) => SyncLeds();
    }

    private async Task OpenAsync(DeviceInformation info)
    {
        try
        {
            var dev = await HidDevice.FromIdAsync(info.Id, Windows.Storage.FileAccessMode.ReadWrite);
            if (dev is null) return; // in use exclusively by a vendor app, or access denied
            dev.InputReportReceived += (d, args) => OnInput(info.Id, args.Report);
            lock (_devices) _devices[info.Id] = dev;
            log.LogInformation("HID headset connected: {Name} ({Vid:X4}:{Pid:X4})", info.Name, dev.VendorId, dev.ProductId);
        }
        catch (Exception ex) { log.LogInformation("HID headset {Name} not usable: {Error}", info.Name, ex.Message); }
    }

    private async void OnInput(string id, HidInputReport report)
    {
        try
        {
            var hook = Bool(report, TelephonyPage, UsageHookSwitch);
            var mute = Bool(report, TelephonyPage, UsageMute);
            (bool Hook, bool Mute) last;
            lock (_lastInput) { _lastInput.TryGetValue(id, out last); _lastInput[id] = (hook ?? last.Hook, mute ?? last.Mute); }

            var focused = calls.FocusedCall;
            var ringing = calls.Calls.FirstOrDefault(c => c.State == CallState.IncomingRinging);

            if (hook is { } h && h != last.Hook)
            {
                if (h && ringing is not null) await calls.AnswerAsync(ringing.Id);
                else if (!h && focused is { IsLive: true }) await calls.HangupAsync(focused.Id);
            }
            // Mute is reported as a one-shot press on most devices → toggle.
            if (mute == true && !last.Mute && focused is { IsLive: true })
                await calls.SetMuteAsync(focused.Id, !focused.IsMuted);
        }
        catch (Exception ex) { log.LogDebug(ex, "HID input handling failed"); }
    }

    private void SyncLeds()
    {
        var focused = calls.FocusedCall;
        var offHook = focused?.IsLive == true;
        var ring = calls.Calls.Any(c => c.State == CallState.IncomingRinging);
        var muted = focused?.IsMuted == true;
        HidDevice[] devs;
        lock (_devices) devs = _devices.Values.ToArray();
        foreach (var d in devs)
        {
            try
            {
                var r = d.CreateOutputReport();
                SetLed(r, LedOffHook, offHook);
                SetLed(r, LedRing, ring);
                SetLed(r, LedMute, muted);
                _ = d.SendOutputReportAsync(r);
            }
            catch { /* device does not expose these LEDs */ }
        }
    }

    private static bool? Bool(HidInputReport r, ushort page, ushort usage)
    {
        try { return r.GetBooleanControl(page, usage)?.IsActive; } catch { return null; }
    }

    private static void SetLed(HidOutputReport r, ushort usage, bool on)
    {
        try { var c = r.GetBooleanControl(LedPage, usage); if (c is not null) c.IsActive = on; } catch { }
    }

    public void Dispose()
    {
        if (_watcher is { Status: DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted }) _watcher.Stop();
        lock (_devices) { foreach (var d in _devices.Values) d.Dispose(); _devices.Clear(); }
    }
}
