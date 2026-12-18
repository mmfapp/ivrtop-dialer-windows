using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Infrastructure;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Security;
using IVRTOP.Dialer.Sip;

namespace IVRTOP.Dialer.App.ViewModels;

/// <summary>
/// Voicemail: MWI counts come from SIP NOTIFY (any PBX). Message list / playback need a PBX provider
/// (IVRTOP API); without one, "Call voicemail" dials the account's voicemail number.
/// </summary>
public sealed partial class VoicemailViewModel(ISipAccountManager accounts, IRegistrationManager registration, IPbxIntegrationProvider pbx, ICallManager calls) : ObservableObject
{
    public ObservableCollection<VoicemailMessage> Messages { get; } = [];
    public ObservableCollection<AccountStatus> Mailboxes { get; } = [];
    [ObservableProperty] public partial bool ProviderAvailable { get; set; }
    [ObservableProperty] public partial bool IsEmpty { get; set; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        Mailboxes.Clear();
        foreach (var s in registration.GetAll()) Mailboxes.Add(s);
        Messages.Clear();
        foreach (var a in accounts.Accounts.Where(pbx.IsAvailableFor))
        {
            ProviderAvailable = true;
            foreach (var m in await pbx.GetVoicemailsAsync(a)) Messages.Add(m);
        }
        IsEmpty = Messages.Count == 0;
    }

    [RelayCommand]
    private async Task CallVoicemailAsync(AccountStatus mailbox)
    {
        var a = accounts.Find(mailbox.AccountId);
        if (a?.VoicemailNumber is { Length: > 0 } vm) await calls.DialAsync(vm, a.Id);
    }

    [RelayCommand]
    private async Task CallBackAsync(VoicemailMessage m) => await calls.DialAsync(m.CallerNumber, m.AccountId);

    [RelayCommand]
    private async Task DeleteAsync(VoicemailMessage m)
    {
        var a = accounts.Find(m.AccountId);
        if (a is null) return;
        await pbx.DeleteVoicemailAsync(a, m.Id);
        Messages.Remove(m);
    }
}

/// <summary>BLF board for business extensions (only for PBXs that enable BLF).</summary>
public sealed partial class ExtensionsViewModel(PresenceManager presence, ISipAccountManager accounts, IPbxIntegrationProvider pbx, ICallManager calls, IUiDispatcher ui) : ObservableObject
{
    public ObservableCollection<ExtensionEntry> Extensions { get; } = [];
    [ObservableProperty] public partial string ManualExtensions { get; set; } = "";
    [ObservableProperty] public partial bool IsEmpty { get; set; } = true;

    public async Task LoadAsync()
    {
        presence.Changed -= OnChanged;
        presence.Changed += OnChanged;
        var acc = accounts.DefaultAccount;
        if (acc is null) return;
        var list = pbx.IsAvailableFor(acc) ? await pbx.GetExtensionsAsync(acc) : [];
        if (list.Count > 0) await presence.SubscribeAsync(acc.Id, list);
        Rebuild();
    }

    [RelayCommand]
    private async Task SubscribeManualAsync()
    {
        var acc = accounts.DefaultAccount;
        if (acc is null) return;
        var entries = ManualExtensions.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(e => new ExtensionEntry { Extension = e.Trim(), Name = e.Trim() }).ToList();
        await presence.SubscribeAsync(acc.Id, entries);
        Rebuild();
    }

    [RelayCommand] private async Task CallAsync(ExtensionEntry e) => await calls.DialAsync(e.Extension, e.AccountId, e.Name);

    [RelayCommand]
    private Task TransferToAsync(ExtensionEntry e) =>
        calls.FocusedCall is { IsLive: true } c ? calls.BlindTransferAsync(c.Id, e.Extension) : Task.CompletedTask;

    private void OnChanged(object? sender, ExtensionEntry e) => ui.Post(Rebuild);

    private void Rebuild()
    {
        Extensions.Clear();
        foreach (var e in presence.Entries) Extensions.Add(e);
        IsEmpty = Extensions.Count == 0;
    }
}

/// <summary>Technical diagnostics (hidden from the main flow): engine, registrations, audio, network, logs.</summary>
public sealed partial class DiagnosticsViewModel(ISipEngine engine, IRegistrationManager registration, ISipAccountManager accounts,
    IAudioDeviceManager audio, IDeviceIdentity device) : ObservableObject
{
    [ObservableProperty] public partial string Report { get; set; } = "";

    [RelayCommand]
    public void Refresh()
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"IVRTOP Dialer {device.AppVersion} ֲ· {device.Platform}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Instance: {device.InstanceId}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"SIP engine: {(engine.IsRunning ? "running" : "stopped")} ֲ· pjsip {engine.EngineVersion}");
        sb.AppendLine();
        foreach (var a in accounts.Accounts)
        {
            var st = registration.GetStatus(a.Id);
            sb.AppendLine(CultureInfo.InvariantCulture, $"[{a.DisplayName}] {a.Username}@{a.Domain} via {a.Transport} (registrar {a.Registrar ?? "-"}, proxy {a.OutboundProxy ?? "-"})");
            sb.AppendLine(CultureInfo.InvariantCulture, $"    state={st.State} code={st.LastStatusCode} msg={st.Message} since={st.ChangedAt.ToLocalTime():HH:mm:ss} srtp={a.Srtp} ice={a.IceEnabled}");
        }
        sb.AppendLine();
        sb.AppendLine("Capture devices:");
        foreach (var d in audio.CaptureDevices) sb.AppendLine(CultureInfo.InvariantCulture, $"    #{d.Index} {d.Name} ({d.Driver})");
        sb.AppendLine("Playback devices:");
        foreach (var d in audio.PlaybackDevices) sb.AppendLine(CultureInfo.InvariantCulture, $"    #{d.Index} {d.Name} ({d.Driver})");
        sb.AppendLine("Ringer devices:");
        foreach (var d in audio.RingerDevices) sb.AppendLine(CultureInfo.InvariantCulture, $"    {d.Name}{(d.IsDefault ? " (default)" : "")}");
        Report = sb.ToString();
    }

    /// <summary>Support bundle: diagnostics + last log file, redacted (no passwords / tokens / SRTP keys).</summary>
    public async Task<string> CreateSupportBundleAsync()
    {
        Refresh();
        var path = Path.Combine(Path.GetTempPath(), $"ivrtop-support-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        var sb = new StringBuilder(Report);
        var log = new DirectoryInfo(AppPaths.Logs).EnumerateFiles("dialer-*.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        if (log is not null)
        {
            await using var fs = new FileStream(log.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var r = new StreamReader(fs);
            var text = await r.ReadToEndAsync();
            sb.AppendLine().AppendLine("----- log -----").Append(LogRedactor.Redact(text.Length > 2_000_000 ? text[^2_000_000..] : text));
        }
        await File.WriteAllTextAsync(path, sb.ToString());
        return path;
    }
}
