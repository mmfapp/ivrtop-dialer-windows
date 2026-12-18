using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IVRTOP.Dialer.App.Services;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Input;
using IVRTOP.Dialer.Core.Integrations;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Infrastructure.Data;
using IVRTOP.Dialer.Integrations.ClickToCall;
using IVRTOP.Dialer.Security;

namespace IVRTOP.Dialer.App.ViewModels;

/// <summary>Windows 11-style settings. Every change is persisted immediately (no "Save" button).</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsStore _store;
    private readonly IAudioDeviceManager _audio;
    private readonly IBlockListRepository _blocks;
    private readonly LocalApiClientRepository _apiClients;
    private readonly ILocalIntegrationService _localApi;
    private readonly IUpdateService _updates;
    private readonly ISecureCredentialStore _credentials;
    private readonly ICallHistoryRepository _history;
    private readonly ILocalizer _loc;
    private readonly ThemeService _theme;
    private readonly WindowManager _windows;
    private readonly ISystemTrayService _tray;
    private readonly AppLockService _lock;
    private bool _revertingLock;
    private bool _loading;
    private HotkeyItem? _recording;

    /// <summary>The global keyboard shortcuts (Settings > Keyboard shortcuts), saved and re-registered on every change.</summary>
    public ObservableCollection<HotkeyItem> Hotkeys { get; } = [];

    public AppSettings S => _store.Current;
    public ObservableCollection<string> CaptureDevices { get; } = [];
    public ObservableCollection<string> PlaybackDevices { get; } = [];
    public ObservableCollection<RingerDevice> RingerDevices { get; } = [];
    public ObservableCollection<BlockRule> BlockRules { get; } = [];
    /// <summary>The weekly DND schedule (Settings > Do not disturb), saved on every change.</summary>
    public ObservableCollection<DndWindowItem> DndWindows { get; } = [];
    public const int MaxDndWindows = 50;   // as on the Mac
    public ObservableCollection<LocalApiClient> ApiClients { get; } = [];
    public IReadOnlyList<KeyValuePair<string, string>> Ringtones { get; } = IVRTOP.Dialer.Audio.ToneSynth.Ringtones.Where(r => r.Key != "call-waiting").ToArray();
    public string Version => _updates.CurrentVersion;

    [ObservableProperty] public partial int LanguageIndex { get; set; }
    [ObservableProperty] public partial int ThemeIndex { get; set; }
    [ObservableProperty] public partial int CloseBehaviorIndex { get; set; }
    [ObservableProperty] public partial int PopupPositionIndex { get; set; }
    [ObservableProperty] public partial bool StartWithWindows { get; set; }
    [ObservableProperty] public partial bool StartMinimized { get; set; }
    [ObservableProperty] public partial bool CompactAlwaysOnTop { get; set; }
    [ObservableProperty] public partial bool CallWaiting { get; set; }
    [ObservableProperty] public partial bool UseToastForIncoming { get; set; }
    [ObservableProperty] public partial string? CaptureDevice { get; set; }
    [ObservableProperty] public partial string? PlaybackDevice { get; set; }
    [ObservableProperty] public partial RingerDevice? RingerDevice { get; set; }
    [ObservableProperty] public partial bool RingOnBoth { get; set; }
    [ObservableProperty] public partial double RingerVolume { get; set; }
    [ObservableProperty] public partial bool EchoCancellation { get; set; }
    [ObservableProperty] public partial bool NoiseSuppression { get; set; }
    [ObservableProperty] public partial bool AutoGain { get; set; }
    [ObservableProperty] public partial bool KeypadTones { get; set; }
    [ObservableProperty] public partial double MicLevel { get; set; }
    [ObservableProperty] public partial int DndActionIndex { get; set; }
    [ObservableProperty] public partial bool DndAllowFavorites { get; set; }
    [ObservableProperty] public partial bool DndScheduleEnabled { get; set; }
    [ObservableProperty] public partial bool BlockAnonymous { get; set; }
    [ObservableProperty] public partial bool AllowListOnly { get; set; }
    [ObservableProperty] public partial string NewBlockPattern { get; set; } = "";
    [ObservableProperty] public partial bool NewBlockIsPrefix { get; set; }
    [ObservableProperty] public partial int CrmTriggerIndex { get; set; }
    [ObservableProperty] public partial string CrmUrlTemplate { get; set; } = "";
    [ObservableProperty] public partial string CrmAllowedHosts { get; set; } = "";
    [ObservableProperty] public partial string WebhookUrl { get; set; } = "";
    [ObservableProperty] public partial string WebhookSecret { get; set; } = "";
    [ObservableProperty] public partial bool WebhookOnStart { get; set; }
    [ObservableProperty] public partial bool WebhookOnEnd { get; set; }
    [ObservableProperty] public partial string? CrmError { get; set; }
    [ObservableProperty] public partial bool LocalApiEnabled { get; set; }
    [ObservableProperty] public partial bool HeadsetIntegration { get; set; }
    [ObservableProperty] public partial bool BetaChannel { get; set; }
    [ObservableProperty] public partial bool AutoInstallUpdates { get; set; }
    [ObservableProperty] public partial string? UpdateStatus { get; set; }
    [ObservableProperty] public partial string? Message { get; set; }

    public SettingsViewModel(ISettingsStore store, IAudioDeviceManager audio, IBlockListRepository blocks, LocalApiClientRepository apiClients,
        ILocalIntegrationService localApi, IUpdateService updates, ISecureCredentialStore credentials, ICallHistoryRepository history,
        ILocalizer loc, ThemeService theme, WindowManager windows, ISystemTrayService tray, AppLockService appLock)
    {
        _store = store; _audio = audio; _blocks = blocks; _apiClients = apiClients; _localApi = localApi; _updates = updates;
        _credentials = credentials; _history = history; _loc = loc; _theme = theme; _windows = windows; _tray = tray; _lock = appLock;
    }

    public async Task LoadAsync()
    {
        _loading = true;
        var s = S;
        LanguageIndex = s.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        ThemeIndex = (int)s.Theme; CloseBehaviorIndex = (int)s.CloseBehavior; PopupPositionIndex = (int)s.IncomingPopupPosition;
        StartWithWindows = s.StartWithWindows; StartMinimized = s.StartMinimized; CompactAlwaysOnTop = s.CompactAlwaysOnTop;
        CallWaiting = s.CallWaitingEnabled; UseToastForIncoming = s.UseAppNotificationsForIncoming;
        CaptureDevices.Clear(); CaptureDevices.Add(_loc["Audio_SystemDefault"]); foreach (var d in _audio.CaptureDevices) CaptureDevices.Add(d.Name);
        PlaybackDevices.Clear(); PlaybackDevices.Add(_loc["Audio_SystemDefault"]); foreach (var d in _audio.PlaybackDevices) PlaybackDevices.Add(d.Name);
        RingerDevices.Clear(); foreach (var d in _audio.RingerDevices) RingerDevices.Add(d);
        CaptureDevice = s.Audio.CaptureDevice ?? CaptureDevices[0];
        PlaybackDevice = s.Audio.PlaybackDevice ?? PlaybackDevices[0];
        RingerDevice = RingerDevices.FirstOrDefault(r => r.Id == s.Audio.RingerDeviceId) ?? RingerDevices.FirstOrDefault(r => r.IsDefault);
        RingOnBoth = s.Audio.RingOnBothDevices; RingerVolume = s.Audio.RingerVolume * 100;
        EchoCancellation = s.Audio.EchoCancellation; NoiseSuppression = s.Audio.NoiseSuppression; AutoGain = s.Audio.AutoGainControl; KeypadTones = s.Audio.KeypadTones;
        DndActionIndex = (int)s.Dnd.Action; DndAllowFavorites = s.Dnd.AllowFavorites; DndScheduleEnabled = s.Dnd.Schedule.Enabled;
        DndWindows.Clear();
        foreach (var w in s.Dnd.Schedule.Windows.Take(MaxDndWindows))
            DndWindows.Add(new DndWindowItem(SaveDndWindows) { DayIndex = (int)w.Day, From = w.From.ToTimeSpan(), To = w.To.ToTimeSpan() });
        CanAddDndWindow = DndWindows.Count < MaxDndWindows;
        LoadHotkeys(s.Hotkeys);
        AppLockEnabled = s.AppLockEnabled;
        BlockAnonymous = s.BlockAnonymous; AllowListOnly = s.BlockMode == BlockListMode.AllowListOnly;
        CrmTriggerIndex = (int)s.Crm.OpenUrlOn; CrmUrlTemplate = s.Crm.UrlTemplate ?? ""; CrmAllowedHosts = string.Join(", ", s.Crm.AllowedHosts);
        WebhookUrl = s.Crm.WebhookUrl ?? ""; WebhookOnStart = s.Crm.WebhookOnStart; WebhookOnEnd = s.Crm.WebhookOnEnd;
        LocalApiEnabled = s.LocalApiEnabled; HeadsetIntegration = s.HeadsetIntegrationEnabled;
        BetaChannel = s.UpdateChannel == "beta"; AutoInstallUpdates = s.AutoInstallUpdates;
        BlockRules.Clear(); foreach (var r in await _blocks.GetAllAsync()) BlockRules.Add(r);
        ApiClients.Clear(); foreach (var c in await _apiClients.GetAllAsync()) ApiClients.Add(c);
        _loading = false;
    }

    private Task Save(Action<AppSettings> m) => _loading ? Task.CompletedTask : _store.SaveAsync(m);

    partial void OnLanguageIndexChanged(int value) { _ = Save(s => s.Language = value == 1 ? "en-US" : "he-IL"); if (!_loading) Message = _loc["Settings_RestartForLanguage"]; }
    partial void OnThemeIndexChanged(int value)
    {
        if (_loading) return;
        _store.Current.Theme = (AppTheme)value; // apply immediately, persist asynchronously
        _windows.ApplyThemeToAll();
        _ = _store.SaveAsync();
    }
    partial void OnCloseBehaviorIndexChanged(int value) => _ = Save(s => s.CloseBehavior = (CloseBehavior)value);
    partial void OnPopupPositionIndexChanged(int value) => _ = Save(s => s.IncomingPopupPosition = (IncomingPopupPosition)value);
    partial void OnStartMinimizedChanged(bool value) => _ = Save(s => s.StartMinimized = value);
    partial void OnCompactAlwaysOnTopChanged(bool value) { _ = Save(s => s.CompactAlwaysOnTop = value); if (!_loading) _windows.ApplyCompactTopmost(value); }
    partial void OnCallWaitingChanged(bool value) => _ = Save(s => s.CallWaitingEnabled = value);
    partial void OnUseToastForIncomingChanged(bool value) => _ = Save(s => s.UseAppNotificationsForIncoming = value);
    partial void OnRingOnBothChanged(bool value) => _ = Save(s => s.Audio.RingOnBothDevices = value);
    partial void OnRingerVolumeChanged(double value) => _ = Save(s => s.Audio.RingerVolume = value / 100);
    partial void OnKeypadTonesChanged(bool value) => _ = Save(s => s.Audio.KeypadTones = value);
    partial void OnDndActionIndexChanged(int value) => _ = Save(s => s.Dnd.Action = (DndAction)value);
    partial void OnDndAllowFavoritesChanged(bool value) => _ = Save(s => s.Dnd.AllowFavorites = value);
    partial void OnDndScheduleEnabledChanged(bool value) => _ = Save(s => s.Dnd.Schedule.Enabled = value);

    [ObservableProperty] public partial bool CanAddDndWindow { get; set; } = true;

    private void SaveDndWindows()
    {
        var list = DndWindows.Select(w => w.ToWindow()).ToList();
        CanAddDndWindow = list.Count < MaxDndWindows;
        _ = Save(s => s.Dnd.Schedule.Windows = list);
    }

    [RelayCommand]
    private void AddDndWindow()
    {
        if (DndWindows.Count >= MaxDndWindows) return;
        // Evenings are the common case (as on the Mac); the user picks the day.
        DndWindows.Add(new DndWindowItem(SaveDndWindows) { DayIndex = (int)DayOfWeek.Sunday, From = new TimeSpan(22, 0, 0), To = new TimeSpan(7, 0, 0) });
        SaveDndWindows();
    }

    [RelayCommand]
    private void RemoveDndWindow(DndWindowItem w)
    {
        if (DndWindows.Remove(w)) SaveDndWindows();
    }

    // ---- App lock (Windows Hello) ----------------------------------------------------------------
    [ObservableProperty] public partial bool AppLockEnabled { get; set; }
    [ObservableProperty] public partial bool CanChangeAppLock { get; set; } = true;

    /// <summary>Switching the lock on or off needs Windows Hello first: on, to be sure the user can unlock; off, so
    /// someone at an unlocked app cannot remove it. A failed check puts the switch back.</summary>
    partial void OnAppLockEnabledChanged(bool value)
    {
        if (_loading || _revertingLock || value == S.AppLockEnabled) return;
        _ = ChangeAppLockAsync(value);
    }

    private async Task ChangeAppLockAsync(bool value)
    {
        CanChangeAppLock = false;
        try
        {
            string? problem = null;
            if (!await AppLockService.IsHelloAvailableAsync()) problem = _loc["AppLock_HelloMissing"];
            else if (_windows.Main is not { } w || !await _lock.VerifyAsync(w)) problem = _loc["AppLock_NotVerified"];
            if (problem is not null && !(value == false && problem == _loc["AppLock_HelloMissing"]))
            {
                _revertingLock = true;
                AppLockEnabled = !value;
                _revertingLock = false;
                Message = problem;
                return;
            }
            await _store.SaveAsync(s => s.AppLockEnabled = value);   // switching off without Hello is allowed
            _lock.SettingChanged(value);
            Message = null;
        }
        finally { CanChangeAppLock = true; }
    }

    // ---- Keyboard shortcuts ----------------------------------------------------------------------
    private static string HotkeyLabelKey(string action) =>
        "Hotkey_" + string.Concat(action.Split('-').Select(p => char.ToUpperInvariant(p[0]) + p[1..]));

    private void LoadHotkeys(IEnumerable<HotkeyBinding> bindings)
    {
        CancelHotkeyRecording();
        Hotkeys.Clear();
        foreach (var b in HotkeyRules.Sanitize(bindings))
        {
            var item = new HotkeyItem(b.Action, _loc[HotkeyLabelKey(b.Action)], OnHotkeyEnabledChanged);
            item.Set(b.Modifiers, b.VirtualKey);
            item.SetEnabledQuietly(b.Enabled);
            Hotkeys.Add(item);
        }
        ApplyHotkeys(save: false);
    }

    /// <summary>Saves the list (unless loading) and registers it again; marks the rows another application holds.</summary>
    private void ApplyHotkeys(bool save = true)
    {
        var list = Hotkeys.Select(h => h.ToBinding()).ToList();
        if (save) _ = _store.SaveAsync(s => s.Hotkeys = list);
        var failed = _tray.RegisterHotkeys(list);
        foreach (var h in Hotkeys) h.Status = failed.Contains(h.Action) ? _loc["Hotkey_InUse"] : "";
    }

    private void OnHotkeyEnabledChanged(HotkeyItem item)
    {
        if (item.Enabled && HotkeyRules.ConflictWith(Hotkeys.Select(h => h.ToBinding()), item.Action, item.Modifiers, item.VirtualKey) is { } other)
        {
            item.SetEnabledQuietly(false);
            item.Status = string.Format(System.Globalization.CultureInfo.CurrentCulture, _loc["Hotkey_Conflict"], _loc[HotkeyLabelKey(other)]);
            return;
        }
        ApplyHotkeys();
    }

    /// <summary>Starts recording a new combination for <paramref name="item"/>. Our own hotkeys are released until it ends,
    /// otherwise Windows would deliver a combination the app already holds as WM_HOTKEY instead of a key press.</summary>
    public void BeginHotkeyRecording(HotkeyItem item)
    {
        if (_recording == item) return;
        CancelHotkeyRecording();
        _tray.SuspendHotkeys();
        _recording = item;
        item.IsRecording = true;
        item.Status = "";
        item.Display = _loc["Hotkey_PressKeys"];
    }

    /// <summary>A key went down while <paramref name="item"/> records. Returns false for a lone modifier (keep waiting).</summary>
    public bool RecordHotkey(HotkeyItem item, uint modifiers, uint vk)
    {
        if (_recording != item) return false;
        if (vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5)) return false;   // Shift, Ctrl, Alt, Win
        if (vk == 0x1B && modifiers == 0) { CancelHotkeyRecording(); return true; }             // Escape
        EndRecording(item);
        string? error = null;
        if (!HotkeyRules.IsValid(modifiers, vk)) error = _loc["Hotkey_Invalid"];
        else if (HotkeyRules.ConflictWith(Hotkeys.Select(h => h.ToBinding()), item.Action, modifiers, vk) is { } other)
            error = string.Format(System.Globalization.CultureInfo.CurrentCulture, _loc["Hotkey_Conflict"], _loc[HotkeyLabelKey(other)]);
        else
        {
            item.Set(modifiers, vk);
            item.SetEnabledQuietly(true);
        }
        ApplyHotkeys(save: error is null);
        if (error is not null) item.Status = error;
        return true;
    }

    /// <summary>Ends a recording without a change (Escape, focus lost, page left).</summary>
    public void CancelHotkeyRecording()
    {
        if (_recording is not { } item) return;
        EndRecording(item);
        ApplyHotkeys(save: false);
    }

    private void EndRecording(HotkeyItem item)
    {
        _recording = null;
        item.IsRecording = false;
        item.Set(item.Modifiers, item.VirtualKey);
    }

    [RelayCommand]
    private void RestoreDefaultHotkeys()
    {
        LoadHotkeys(HotkeyRules.Defaults());
        ApplyHotkeys();
    }
    partial void OnBlockAnonymousChanged(bool value) => _ = Save(s => s.BlockAnonymous = value);
    partial void OnAllowListOnlyChanged(bool value) => _ = Save(s => s.BlockMode = value ? BlockListMode.AllowListOnly : BlockListMode.BlockList);
    partial void OnHeadsetIntegrationChanged(bool value) => _ = Save(s => s.HeadsetIntegrationEnabled = value);
    partial void OnBetaChannelChanged(bool value) => _ = Save(s => s.UpdateChannel = value ? "beta" : "stable");
    partial void OnAutoInstallUpdatesChanged(bool value) => _ = Save(s => s.AutoInstallUpdates = value);

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_loading) return;
        _ = Save(s => s.StartWithWindows = value);
        FirstRunTasks.SetAutoStart(value);
    }

    partial void OnCaptureDeviceChanged(string? value) => _ = ApplyAudioAsync();
    partial void OnPlaybackDeviceChanged(string? value) => _ = ApplyAudioAsync();
    partial void OnRingerDeviceChanged(RingerDevice? value) => _ = Save(s => s.Audio.RingerDeviceId = value?.Id);
    partial void OnEchoCancellationChanged(bool value) => _ = ApplyAudioAsync();
    partial void OnNoiseSuppressionChanged(bool value) => _ = ApplyAudioAsync();
    partial void OnAutoGainChanged(bool value) => _ = ApplyAudioAsync();

    private async Task ApplyAudioAsync()
    {
        if (_loading) return;
        var def = _loc["Audio_SystemDefault"];
        await _store.SaveAsync(s =>
        {
            s.Audio.CaptureDevice = CaptureDevice == def ? null : CaptureDevice;
            s.Audio.PlaybackDevice = PlaybackDevice == def ? null : PlaybackDevice;
            s.Audio.EchoCancellation = EchoCancellation; s.Audio.NoiseSuppression = NoiseSuppression; s.Audio.AutoGainControl = AutoGain;
        });
        await _audio.ApplySettingsAsync(S.Audio);
    }

    partial void OnLocalApiEnabledChanged(bool value)
    {
        if (_loading) return;
        _ = Save(s => s.LocalApiEnabled = value);
        _ = value ? _localApi.StartAsync() : _localApi.StopAsync();
    }

    [RelayCommand] private Task TestRingerAsync() => _audio.PlayTestToneAsync(onRinger: true);
    [RelayCommand] private Task TestEchoAsync() => _audio.PlayTestToneAsync(onRinger: false);
    public void SampleMicLevel() => MicLevel = _audio.GetMicrophoneLevel() * 100;

    [RelayCommand]
    private async Task AddBlockRuleAsync()
    {
        var key = PhoneNumberNormalizer.ToMatchKey(NewBlockPattern, S.DefaultCountryCode);
        if (key.Length == 0) return;
        var r = new BlockRule { Kind = NewBlockIsPrefix ? BlockRuleKind.Prefix : BlockRuleKind.ExactNumber, Pattern = key };
        await _blocks.AddAsync(r);
        BlockRules.Insert(0, r);
        NewBlockPattern = "";
    }

    [RelayCommand]
    private async Task RemoveBlockRuleAsync(BlockRule r)
    {
        await _blocks.RemoveAsync(r.Id);
        BlockRules.Remove(r);
    }

    [RelayCommand]
    private async Task SaveCrmAsync()
    {
        CrmError = null;
        var hosts = CrmAllowedHosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (CrmUrlTemplate.Length > 0 && !UrlTemplate.Validate(CrmUrlTemplate, hosts, out var err)) { CrmError = _loc[$"Crm_{err?.Split(':')[0]}"]; return; }
        await _store.SaveAsync(s =>
        {
            s.Crm.OpenUrlOn = (CrmTrigger)CrmTriggerIndex; s.Crm.UrlTemplate = CrmUrlTemplate.Length > 0 ? CrmUrlTemplate : null;
            s.Crm.AllowedHosts = hosts; s.Crm.WebhookUrl = WebhookUrl.Length > 0 ? WebhookUrl : null;
            s.Crm.WebhookOnStart = WebhookOnStart; s.Crm.WebhookOnEnd = WebhookOnEnd;
        });
        if (WebhookSecret.Length > 0) { await _credentials.SetAsync(CrmSettings.WebhookSecretKey, WebhookSecret); WebhookSecret = ""; }
        Message = _loc["Common_Saved"];
    }

    [RelayCommand]
    private async Task RevokeApiClientAsync(LocalApiClient c)
    {
        await _apiClients.RemoveAsync(c.ClientId);
        ApiClients.Remove(c);
    }

    [RelayCommand]
    private async Task CheckUpdatesAsync()
    {
        if (!_updates.IsSupported) { UpdateStatus = _loc["Update_NotSupported"]; return; }
        UpdateStatus = _loc["Update_Checking"];
        var info = await _updates.CheckAsync();
        UpdateStatus = info is null ? _loc["Update_UpToDate"] : _loc.Format("Update_Available", info.Version);
    }

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        UpdateStatus = _loc["Update_Downloading"];
        await _updates.DownloadAsync();
        if (!await _updates.ApplyAndRestartAsync()) UpdateStatus = _loc["Update_DeferredActiveCall"];
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "RelayCommand needs an instance method")]
    [RelayCommand] private async Task OpenDefaultAppsAsync() => await Windows.System.Launcher.LaunchUriAsync(ProtocolRegistration.DefaultAppsSettingsUri);
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "RelayCommand needs an instance method")]
    [RelayCommand] private async Task OpenWebsiteAsync() => await Windows.System.Launcher.LaunchUriAsync(new Uri("https://ivr.top"));
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "RelayCommand needs an instance method")]
    [RelayCommand] private async Task OpenLogsFolderAsync() => await Windows.System.Launcher.LaunchFolderPathAsync(AppPaths.Logs);

    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        await _history.ClearAsync();
        Message = _loc["Common_Done"];
    }

    /// <summary>"Delete all my data": secrets, DB, settings, logs. The app exits afterwards.</summary>
    public async Task DeleteAllDataAsync()
    {
        await _credentials.DeleteAllAsync();
        FirstRunTasks.SetAutoStart(false);
        await App.Current!.ExitAsync();
        AppPaths.PurgeAll();
    }
}
