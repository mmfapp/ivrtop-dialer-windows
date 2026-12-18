using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Activation;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Sip.Discovery;

namespace IVRTOP.Dialer.App.ViewModels;

public sealed partial class AccountsViewModel(ISipAccountManager accounts, IRegistrationManager registration, ShellViewModel shell) : ObservableObject
{
    public ShellViewModel Shell { get; } = shell;
    public ISipAccountManager Manager => accounts;

    [RelayCommand] private Task ReconnectAsync(AccountStatusItem item) => registration.ReconnectAsync(item.Id);
    [RelayCommand] private Task SetDefaultAsync(AccountStatusItem item) => accounts.SetDefaultAsync(item.Id);

    [RelayCommand]
    private Task ToggleEnabledAsync(AccountStatusItem item)
    {
        var a = accounts.Find(item.Id);
        return a is null ? Task.CompletedTask : accounts.SetEnabledAsync(a.Id, !a.IsEnabled);
    }

    public Task DeleteAsync(Guid id) => accounts.RemoveAsync(id);
}

/// <summary>
/// Add / edit account. "Simple" mode = domain + user + password with automatic detection;
/// "Advanced" exposes every SIP parameter. Managed (provisioned) accounts are read-only unless policy allows.
/// </summary>
public sealed partial class AccountEditorViewModel(ISipAccountManager accounts, SipAutoDetector detector, ILocalizer loc) : ObservableObject
{
    private SipAccount _model = new();
    private CancellationTokenSource? _detectCts;

    public IReadOnlyList<SipTransport> Transports { get; } = [SipTransport.Auto, SipTransport.Tls, SipTransport.Tcp, SipTransport.Udp];
    public IReadOnlyList<SrtpMode> SrtpModes { get; } = Enum.GetValues<SrtpMode>();
    public IReadOnlyList<DtmfMode> DtmfModes { get; } = [DtmfMode.Rfc4733, DtmfMode.SipInfo, DtmfMode.InBand];
    public IReadOnlyList<NatTraversalMode> NatModes { get; } = Enum.GetValues<NatTraversalMode>();
    public IReadOnlyList<DialNumberFormat> DialFormats { get; } = Enum.GetValues<DialNumberFormat>();
    public IReadOnlyList<string> Colors { get; } = ["#10B2B4", "#0A78A6", "#5762A8", "#A1418F", "#0E9F6E", "#EA580C", "#64748B"];
    public ObservableCollection<string> DetectionLog { get; } = [];

    [ObservableProperty] public partial bool IsNew { get; set; } = true;
    [ObservableProperty] public partial bool IsManaged { get; set; }
    [ObservableProperty] public partial bool ShowAdvanced { get; set; }
    [ObservableProperty] public partial string DisplayName { get; set; } = "";
    [ObservableProperty] public partial string PhoneNumber { get; set; } = "";
    [ObservableProperty] public partial string Username { get; set; } = "";
    [ObservableProperty] public partial string AuthUsername { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string Domain { get; set; } = "";
    [ObservableProperty] public partial string Registrar { get; set; } = "";
    [ObservableProperty] public partial string OutboundProxy { get; set; } = "";
    [ObservableProperty] public partial string Realm { get; set; } = "";
    [ObservableProperty] public partial double Port { get; set; } = double.NaN;
    [ObservableProperty] public partial SipTransport Transport { get; set; } = SipTransport.Auto;
    [ObservableProperty] public partial bool RequireTls { get; set; }
    [ObservableProperty] public partial SrtpMode Srtp { get; set; } = SrtpMode.Optional;
    [ObservableProperty] public partial DtmfMode Dtmf { get; set; } = DtmfMode.Rfc4733;
    [ObservableProperty] public partial NatTraversalMode Nat { get; set; } = NatTraversalMode.Auto;
    [ObservableProperty] public partial double RegExpires { get; set; } = 300;
    [ObservableProperty] public partial double KeepAlive { get; set; } = 15;
    [ObservableProperty] public partial string StunServers { get; set; } = "";
    [ObservableProperty] public partial string TurnServer { get; set; } = "";
    [ObservableProperty] public partial string TurnUsername { get; set; } = "";
    [ObservableProperty] public partial string TurnPassword { get; set; } = "";
    [ObservableProperty] public partial bool IceEnabled { get; set; } = true;
    [ObservableProperty] public partial string VoicemailNumber { get; set; } = "";
    /// <summary>Allowed outgoing caller IDs, comma separated (CallerIdRules.ParseList).</summary>
    [ObservableProperty] public partial string CallerIds { get; set; } = "";
    [ObservableProperty] public partial DialNumberFormat DialFormat { get; set; }
    [ObservableProperty] public partial string ColorHex { get; set; } = "#10B2B4";
    [ObservableProperty] public partial bool AcceptIncoming { get; set; } = true;
    [ObservableProperty] public partial bool AllowOutgoing { get; set; } = true;
    [ObservableProperty] public partial bool IsDefault { get; set; }

    [ObservableProperty] public partial bool IsDetecting { get; set; }
    [ObservableProperty] public partial string? DetectionStatus { get; set; }
    [ObservableProperty] public partial bool DetectionSucceeded { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }

    public void Load(SipAccount? a, bool asNew = false)
    {
        _model = a?.Clone() ?? new SipAccount();
        IsNew = a is null || asNew; IsManaged = a?.Managed is not null;
        DisplayName = _model.DisplayName; PhoneNumber = _model.PhoneNumber; Username = _model.Username; AuthUsername = _model.AuthUsername ?? "";
        Domain = _model.Domain; Registrar = _model.Registrar ?? ""; OutboundProxy = _model.OutboundProxy ?? ""; Realm = _model.Realm ?? "";
        Port = _model.Port ?? double.NaN; Transport = _model.Transport; RequireTls = _model.RequireTls; Srtp = _model.Srtp; Dtmf = _model.Dtmf;
        Nat = _model.Nat; RegExpires = _model.RegistrationExpirySeconds; KeepAlive = _model.KeepAliveSeconds; StunServers = string.Join(", ", _model.StunServers);
        TurnServer = _model.TurnServer ?? ""; TurnUsername = _model.TurnUsername ?? ""; IceEnabled = _model.IceEnabled; VoicemailNumber = _model.VoicemailNumber ?? "";
        CallerIds = string.Join(", ", CallerIdRules.Allowed(_model));
        DialFormat = _model.DialFormat; ColorHex = _model.ColorHex; AcceptIncoming = _model.AcceptIncoming; AllowOutgoing = _model.AllowOutgoing; IsDefault = _model.IsDefault;
        Password = ""; TurnPassword = "";
        ShowAdvanced = !IsNew;
    }

    /// <summary>Simple mode: find the right transport/server with a controlled, Fail2Ban-safe REGISTER probe.</summary>
    [RelayCommand]
    private async Task DetectAsync()
    {
        if (string.IsNullOrWhiteSpace(Domain) || string.IsNullOrWhiteSpace(Username) || string.IsNullOrEmpty(Password))
        {
            Error = loc["Account_FillRequired"];
            return;
        }
        _detectCts?.Cancel();
        var cts = _detectCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        IsDetecting = true; DetectionSucceeded = false; Error = null; DetectionLog.Clear();
        var progress = new Progress<DetectionProgress>(p => DetectionStatus = loc[$"Detect_{p.Stage}"]);
        try
        {
            var r = await detector.DetectAsync(Domain, Username, Password, string.IsNullOrWhiteSpace(AuthUsername) ? null : AuthUsername, RequireTls, progress, cts.Token);
            foreach (var line in r.Diagnostics) DetectionLog.Add(line);
            DetectionStatus = loc[$"Detect_{r.Stage}"];
            DetectionSucceeded = r.Success;
            if (r.Working is { } w)
            {
                Transport = w.Transport;
                if (w.Source == "srv" || !w.Host.Equals(Domain, StringComparison.OrdinalIgnoreCase) || w.Port is not (5060 or 5061))
                    Registrar = $"{w.Host}:{w.Port}";
                Srtp = w.Transport == SipTransport.Tls ? SrtpMode.Optional : SrtpMode.Disabled;
            }
        }
        catch (OperationCanceledException) { DetectionStatus = loc["Detect_Failed"]; }
        finally { IsDetecting = false; }
    }

    [RelayCommand] private void CancelDetect() => _detectCts?.Cancel();

    public async Task<bool> SaveAsync()
    {
        Error = null;
        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Domain)) { Error = loc["Account_FillRequired"]; return false; }
        if (IsNew && string.IsNullOrEmpty(Password)) { Error = loc["Account_PasswordRequired"]; return false; }
        if (RequireTls && Transport is not SipTransport.Tls) { Error = loc["Account_TlsRequired"]; return false; }
        var callerIds = CallerIdRules.ParseList(CallerIds, out var badCallerIds);
        if (badCallerIds.Count > 0) { Error = string.Format(System.Globalization.CultureInfo.CurrentCulture, loc["Account_CallerIdInvalid"], badCallerIds[0]); return false; }

        var a = _model;
        a.DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? $"{Username}@{Domain}" : DisplayName.Trim();
        a.PhoneNumber = PhoneNumber.Trim(); a.Username = Username.Trim(); a.AuthUsername = Null(AuthUsername);
        a.Domain = Domain.Trim().Replace("sip:", "", StringComparison.OrdinalIgnoreCase); a.Registrar = Null(Registrar); a.OutboundProxy = Null(OutboundProxy); a.Realm = Null(Realm);
        a.Port = double.IsNaN(Port) || Port <= 0 ? null : (int)Port;
        a.Transport = Transport; a.RequireTls = RequireTls; a.Srtp = Srtp; a.Dtmf = Dtmf; a.Nat = Nat;
        a.RegistrationExpirySeconds = (int)RegExpires; a.KeepAliveSeconds = (int)KeepAlive;
        a.StunServers = StunServers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        a.TurnServer = Null(TurnServer); a.TurnUsername = Null(TurnUsername); a.IceEnabled = IceEnabled;
        a.AllowedCallerIds = callerIds;
        if (CallerIdRules.Normalize(a.OutgoingCallerId) is not { } chosen || !callerIds.Contains(chosen)) a.OutgoingCallerId = null;
        a.VoicemailNumber = Null(VoicemailNumber); a.DialFormat = DialFormat; a.ColorHex = ColorHex;
        a.AcceptIncoming = AcceptIncoming; a.AllowOutgoing = AllowOutgoing; a.IsDefault = IsDefault;
        try
        {
            if (IsNew) await accounts.AddAsync(a, Password, Null(TurnPassword));
            else await accounts.UpdateAsync(a, Null(Password), Null(TurnPassword));
            Password = ""; TurnPassword = "";
            return true;
        }
        catch (ArgumentException ex) { Error = loc[$"Account_{ex.Message}"]; return false; }
    }

    private static string? Null(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed record PendingSetupAccount(string Name, string Address, bool IsUpdate);

/// <summary>
/// Setup from a link that carries the credentials: https://ivr.top/dialer/windows?user=..&pass=..
/// (or ivrtop-dialer://setup?..., or pasted into the app). Several accounts per device are supported:
/// every link ADDS its accounts; a link for an existing user@domain UPDATES that account (e.g. new password).
/// Flow: parse + validate → user confirms → password to DPAPI, account to SQLite → registration
/// (transport auto-detected when the link doesn't specify one).
/// </summary>
public sealed partial class SetupViewModel(ISipAccountManager accounts, IRegistrationManager registration, SipAutoDetector detector, ILocalizer loc) : ObservableObject
{
    private IReadOnlyList<SetupLinkData> _pending = [];

    public ObservableCollection<PendingSetupAccount> PendingAccounts { get; } = [];
    [ObservableProperty] public partial string LinkText { get; set; } = "";
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool Succeeded { get; set; }
    [ObservableProperty] public partial bool Failed { get; set; }
    [ObservableProperty] public partial bool HasPending { get; set; }

    public event EventHandler? Completed;

    /// <summary>From a setup link activation (already validated by ActivationParser).</summary>
    public void LoadFromActivation(IReadOnlyDictionary<string, string> parameters)
    {
        if (SetupLink.TryParse(parameters, out var list, out _)) SetPending(list);
    }

    [RelayCommand]
    private void Submit()
    {
        Failed = false; Succeeded = false;
        if (!SetupLink.TryParseText(LinkText, out var list, out _))
        {
            Failed = true;
            Status = loc["Setup_InvalidLink"];
            return;
        }
        LinkText = ""; // don't keep the password on screen
        SetPending(list);
    }

    private void SetPending(IReadOnlyList<SetupLinkData> list)
    {
        _pending = list;
        PendingAccounts.Clear();
        foreach (var d in list)
            PendingAccounts.Add(new PendingSetupAccount(
                d.DisplayName ?? d.Username,
                d.Port is { } port ? $"{d.Username}@{d.Domain}:{port}" : d.ToString(),
                FindExisting(d) is not null));
        HasPending = list.Count > 0;
        Failed = false; Succeeded = false;
        Status = null;
    }

    [RelayCommand]
    private void Cancel()
    {
        _pending = [];
        PendingAccounts.Clear();
        HasPending = false;
        Status = null;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        var todo = _pending;
        if (todo.Count == 0) return;
        IsBusy = true; Failed = false; HasPending = false;
        var ids = new List<Guid>();
        try
        {
            foreach (var d in todo)
            {
                Status = loc.Format("Setup_SavingAccount", d.DisplayName ?? d.Username);
                var account = SetupLink.ToAccount(d);
                if (account.Transport == SipTransport.Auto)
                {
                    var progress = new Progress<DetectionProgress>(pr => Status = $"{d.Username}: {loc[$"Detect_{pr.Stage}"]}");
                    var r = await detector.DetectAsync(d.Port is { } port ? $"{d.Domain}:{port}" : d.Domain, d.Username, d.Password, d.AuthUsername, false, progress, CancellationToken.None);
                    if (r.Stage == DetectionStage.BadCredentials) { Failed = true; Status = $"{d.Username}: {loc["Detect_BadCredentials"]}"; continue; }
                    if (r.Working is { } w)
                    {
                        account.Transport = w.Transport;
                        account.Srtp = w.Transport == SipTransport.Tls ? SrtpMode.Optional : SrtpMode.Disabled;
                        if (w.Source == "srv" || !w.Host.Equals(d.Domain, StringComparison.OrdinalIgnoreCase)) account.Registrar = $"{w.Host}:{w.Port}";
                    }
                }

                if (FindExisting(d) is { } existing)
                {
                    existing.Transport = account.Transport; existing.Srtp = account.Srtp; existing.Registrar = account.Registrar ?? existing.Registrar;
                    existing.AuthUsername = account.AuthUsername; existing.Port = account.Port; existing.OutboundProxy = account.OutboundProxy ?? existing.OutboundProxy;
                    if (d.DisplayName is not null) existing.DisplayName = d.DisplayName;
                    existing.IsEnabled = true;
                    await accounts.UpdateAsync(existing, d.Password);
                    await registration.ReconnectAsync(existing.Id);
                    ids.Add(existing.Id);
                }
                else
                {
                    ids.Add((await accounts.AddAsync(account, d.Password)).Id); // the first account on the device becomes default
                }
            }
            _pending = [];
            PendingAccounts.Clear();
            if (ids.Count == 0) return;

            Status = loc["Setup_TestingConnection"];
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                if (ids.Select(registration.GetStatus).All(st => st.State is RegistrationState.Registered or RegistrationState.AuthFailed or RegistrationState.Failed)) break;
                await Task.Delay(500);
            }
            var ok = ids.Count(id => registration.GetStatus(id).State == RegistrationState.Registered);
            if (ok == todo.Count)
            {
                Succeeded = true;
                Status = loc["Setup_Ready"];
                Completed?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                Failed = true;
                Status = loc.Format("Setup_PartiallyConnected", ok, todo.Count);
            }
        }
        catch (ArgumentException ex) { Failed = true; Status = loc[$"Account_{ex.Message}"]; }
        finally { IsBusy = false; }
    }

    private SipAccount? FindExisting(SetupLinkData d) =>
        accounts.Accounts.FirstOrDefault(a => a.Username.Equals(d.Username, StringComparison.OrdinalIgnoreCase) && a.Domain.Equals(d.Domain, StringComparison.OrdinalIgnoreCase));
}
