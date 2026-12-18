using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Events;
using IVRTOP.Dialer.Core.Policies;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.App.ViewModels;

public sealed partial class AccountStatusItem : ObservableObject
{
    public required Guid Id { get; init; }
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Number { get; set; } = "";
    [ObservableProperty] public partial string ColorHex { get; set; } = "#10B2B4";
    [ObservableProperty] public partial RegistrationState State { get; set; }
    [ObservableProperty] public partial string StateText { get; set; } = "";
    [ObservableProperty] public partial bool IsDefault { get; set; }
    [ObservableProperty] public partial int Voicemails { get; set; }
}

/// <summary>Global app state: aggregate connection status, DND, badges, tray icon state.</summary>
public sealed partial class ShellViewModel : ObservableObject
{
    private readonly ISipAccountManager _accounts;
    private readonly IRegistrationManager _registration;
    private readonly ICallManager _calls;
    private readonly ICallHistoryRepository _history;
    private readonly ISettingsStore _settings;
    private readonly ISystemTrayService _tray;
    private readonly IUiDispatcher _ui;
    private readonly ILocalizer _loc;
    private readonly IAppEventHub _events;

    public ObservableCollection<AccountStatusItem> AccountStatuses { get; } = [];

    [ObservableProperty] public partial RegistrationState OverallState { get; set; } = RegistrationState.Unregistered;
    [ObservableProperty] public partial string OverallStateText { get; set; } = "";
    [ObservableProperty] public partial bool IsDnd { get; set; }
    [ObservableProperty] public partial string? DndUntilText { get; set; }
    [ObservableProperty] public partial int MissedCount { get; set; }
    [ObservableProperty] public partial int VoicemailCount { get; set; }
    [ObservableProperty] public partial bool HasAccounts { get; set; }
    [ObservableProperty] public partial string? EngineProblem { get; set; }
    [ObservableProperty] public partial bool HasActiveCalls { get; set; }

    public ShellViewModel(ISipAccountManager accounts, IRegistrationManager registration, ICallManager calls, ICallHistoryRepository history,
        ISettingsStore settings, ISystemTrayService tray, IUiDispatcher ui, ILocalizer loc, IAppEventHub events)
    {
        _accounts = accounts; _registration = registration; _calls = calls; _history = history; _settings = settings; _tray = tray; _ui = ui; _loc = loc; _events = events;
        _accounts.AccountsChanged += (_, _) => _ui.Post(RebuildAccounts);
        _registration.StatusChanged += (_, _) => _ui.Post(RefreshStatuses);
        _calls.CallAdded += (_, _) => _ui.Post(UpdateTray);
        _calls.CallRemoved += (_, _) => _ui.Post(async () => { await RefreshMissedAsync(); UpdateTray(); });
        _calls.CallUpdated += (_, _) => _ui.Post(UpdateTray);
        _history.Changed += (_, _) => _ui.Post(async () => await RefreshMissedAsync());
        IsDnd = DndEvaluator.IsActive(settings.Current.Dnd, null, DateTimeOffset.UtcNow, TimeZoneInfo.Local);
        RebuildAccounts();
        _ = RefreshMissedAsync();
    }

    public void ReportEngineProblem(string message) => _ui.Post(() => { EngineProblem = message; UpdateTray(); });

    [RelayCommand]
    private async Task ToggleDndAsync() => await SetDndAsync(!IsDnd, null);

    [RelayCommand]
    private async Task DndForHoursAsync(string hours) =>
        await SetDndAsync(true, DateTimeOffset.UtcNow.AddHours(double.Parse(hours, System.Globalization.CultureInfo.InvariantCulture)));

    public async Task SetDndAsync(bool on, DateTimeOffset? until)
    {
        await _settings.SaveAsync(s => { s.Dnd.ManualOn = on; s.Dnd.Until = on ? until : null; });
        IsDnd = on;
        DndUntilText = on && until is { } u ? _loc.Format("Dnd_Until", u.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)) : null;
        _events.Publish(AppEventNames.DndChanged, new Dictionary<string, string?> { ["on"] = on ? "true" : "false", ["until"] = until?.ToString("O") });
        UpdateTray();
    }

    [RelayCommand]
    private Task ReconnectAsync() => _registration.ReconnectAsync();

    public async Task RefreshMissedAsync()
    {
        MissedCount = await _history.CountUnseenMissedAsync();
        UpdateTray();
    }

    private void RebuildAccounts()
    {
        AccountStatuses.Clear();
        foreach (var a in _accounts.Accounts)
            AccountStatuses.Add(new AccountStatusItem { Id = a.Id, Name = a.DisplayName, Number = a.PhoneNumber, ColorHex = a.ColorHex, IsDefault = a.IsDefault });
        HasAccounts = AccountStatuses.Count > 0;
        RefreshStatuses();
    }

    private void RefreshStatuses()
    {
        foreach (var item in AccountStatuses)
        {
            var st = _registration.GetStatus(item.Id);
            item.State = st.State;
            item.StateText = StateText(st);
            item.Voicemails = st.UnreadVoicemails;
        }
        var enabled = AccountStatuses.Where(a => a.State != RegistrationState.Disabled).ToArray();
        OverallState = enabled.Length == 0 ? RegistrationState.Unregistered
            : enabled.All(a => a.State == RegistrationState.Registered) ? RegistrationState.Registered
            : enabled.Any(a => a.State == RegistrationState.Registered) ? RegistrationState.Registered
            : enabled.Any(a => a.State is RegistrationState.Registering or RegistrationState.Resolving) ? RegistrationState.Registering
            : enabled.Any(a => a.State == RegistrationState.AuthFailed) ? RegistrationState.AuthFailed
            : RegistrationState.Unreachable;
        OverallStateText = !HasAccounts ? _loc["Status_NoAccounts"] : _loc[$"Reg_{OverallState}"];
        VoicemailCount = AccountStatuses.Sum(a => a.Voicemails);
        UpdateTray();
    }

    private string StateText(AccountStatus st) => st.State switch
    {
        RegistrationState.AuthFailed when st.Message == "missing-password" => _loc["Reg_MissingPassword"],
        _ => _loc[$"Reg_{st.State}"],
    };

    private void UpdateTray()
    {
        HasActiveCalls = _calls.Calls.Count > 0;
        var (state, tip) =
            _calls.Calls.Any(c => c.State == CallState.IncomingRinging) ? (TrayState.Incoming, _loc["Tray_TipIncoming"]) :
            _calls.Calls.Any(c => c.IsLive) ? (TrayState.Active, _loc["Tray_TipActive"]) :
            IsDnd ? (TrayState.Dnd, _loc["Tray_TipDnd"]) :
            MissedCount > 0 ? (TrayState.Missed, _loc.Format("Tray_TipMissed", MissedCount)) :
            OverallState == RegistrationState.Registered ? (TrayState.Connected, _loc["Tray_TipConnected"]) :
            OverallState is RegistrationState.Registering or RegistrationState.Resolving ? (TrayState.Connecting, _loc["Tray_TipConnecting"]) :
            (TrayState.Disconnected, EngineProblem is null ? _loc["Tray_TipDisconnected"] : _loc["Tray_TipEngineError"]);
        _tray.SetState(state, $"{_loc["AppName"]} – {tip}");
    }
}
