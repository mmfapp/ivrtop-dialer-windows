using System.Collections.Concurrent;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Events;
using IVRTOP.Dialer.Core.Infrastructure;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.Sip;

/// <summary>
/// Owns the lifecycle of every account inside the SIP engine and its registration state.
/// PJSIP's own retry is disabled (reg_retry_interval = 0); this class decides when to retry:
///  - transport / server errors → exponential backoff with jitter (2s … 5min)
///  - 401/407/403 → at most <see cref="ExponentialBackoff.MaxAuthFailures"/> attempts, then stop until the
///    user edits the account or presses "reconnect" (prevents Fail2Ban bans on the PBX)
///  - 404 → stop (user does not exist)
/// </summary>
public sealed class RegistrationManager : IRegistrationManager, IDisposable
{
    private sealed class Runtime(Guid id)
    {
        public Guid Id { get; } = id;
        public int Handle = -1;
        public RegistrationState State = RegistrationState.Unregistered;
        public int LastCode;
        public string? Message;
        public int AuthFailures;
        public int Voicemails;
        public DateTimeOffset ChangedAt = DateTimeOffset.UtcNow;
        public ExponentialBackoff Backoff { get; } = new(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(5));
        public CancellationTokenSource? RetryCts;
        public string ConfigFingerprint = "";
    }

    private readonly ISipEngine _engine;
    private readonly ISipAccountManager _accounts;
    private readonly ISecureCredentialStore _credentials;
    private readonly IDeviceIdentity _device;
    private readonly IAppEventHub _events;
    private readonly ILogger<RegistrationManager> _log;
    private readonly ConcurrentDictionary<Guid, Runtime> _rt = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private bool _started;

    public event EventHandler<AccountStatus>? StatusChanged;

    public RegistrationManager(ISipEngine engine, ISipAccountManager accounts, ISecureCredentialStore credentials,
        IDeviceIdentity device, IAppEventHub events, ILogger<RegistrationManager> log)
    {
        _engine = engine; _accounts = accounts; _credentials = credentials; _device = device; _events = events; _log = log;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        if (_started) return;
        _started = true;
        _engine.EventRaised += OnEngineEvent;
        _accounts.AccountsChanged += OnAccountsChanged;
        await SyncAsync();
    }

    public async Task StopAsync()
    {
        if (!_started) return;
        _started = false;
        _engine.EventRaised -= OnEngineEvent;
        _accounts.AccountsChanged -= OnAccountsChanged;
        foreach (var r in _rt.Values)
        {
            r.RetryCts?.Cancel();
            if (r.Handle >= 0 && _engine.IsRunning)
            {
                // Graceful un-REGISTER so the PBX stops forking calls to this device immediately.
                try { await _engine.SetRegistrationAsync(r.Handle, false).WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            }
        }
    }

    public AccountStatus GetStatus(Guid accountId) =>
        _rt.TryGetValue(accountId, out var r) ? ToStatus(r) : new AccountStatus(accountId, RegistrationState.Unregistered, 0, null, DateTimeOffset.UtcNow, 0);

    public IReadOnlyList<AccountStatus> GetAll() => _rt.Values.Select(ToStatus).ToArray();

    public bool TryGetEngineHandle(Guid accountId, out int handle)
    {
        handle = _rt.TryGetValue(accountId, out var r) ? r.Handle : -1;
        return handle >= 0;
    }

    public bool TryGetAccountId(int engineHandle, out Guid accountId)
    {
        var r = _rt.Values.FirstOrDefault(x => x.Handle == engineHandle);
        accountId = r?.Id ?? Guid.Empty;
        return r is not null;
    }

    public async Task ReconnectAsync(Guid? accountId = null)
    {
        foreach (var r in _rt.Values.Where(x => accountId is null || x.Id == accountId))
        {
            r.AuthFailures = 0; // explicit user action resets the auth-failure lockout
            r.Backoff.Reset();
            r.RetryCts?.Cancel();
            var acc = _accounts.Find(r.Id);
            if (acc is null || !acc.IsEnabled) continue;
            if (r.Handle < 0) { await AttachAsync(acc, r); continue; }
            SetState(r, RegistrationState.Registering, 0, null);
            try { await _engine.SetRegistrationAsync(r.Handle, true); }
            catch (Exception ex) { _log.LogWarning(ex, "Re-register failed for {Account}", r.Id); ScheduleRetry(r); }
        }
    }

    public async Task OnNetworkChangedAsync()
    {
        if (!_engine.IsRunning) return;
        _log.LogInformation("Network change detected - refreshing SIP transports and registrations");
        foreach (var r in _rt.Values) { r.Backoff.Reset(); r.RetryCts?.Cancel(); }
        try { await _engine.HandleNetworkChangeAsync(); }
        catch (Exception ex) { _log.LogWarning(ex, "handle_ip_change failed; falling back to plain re-register"); }
        // pjsua_handle_ip_change re-registers active accounts; also retry those that were failing.
        foreach (var r in _rt.Values.Where(x => x.State is RegistrationState.Unreachable or RegistrationState.Failed))
            await ReconnectAsync(r.Id);
    }

    public Task OnResumeFromSleepAsync() => OnNetworkChangedAsync();

    private async void OnAccountsChanged(object? sender, EventArgs e)
    {
        try { await SyncAsync(); }
        catch (Exception ex) { _log.LogError(ex, "Account sync failed"); }
    }

    /// <summary>Reconciles engine accounts with the configured accounts (add / modify / remove / disable).</summary>
    private async Task SyncAsync()
    {
        if (!_engine.IsRunning) return;
        await _syncGate.WaitAsync();
        try
        {
            var configured = _accounts.Accounts.ToDictionary(a => a.Id);
            foreach (var r in _rt.Values.ToArray())
            {
                if (configured.ContainsKey(r.Id)) continue;
                r.RetryCts?.Cancel();
                if (r.Handle >= 0) { try { await _engine.RemoveAccountAsync(r.Handle); } catch { } }
                _rt.TryRemove(r.Id, out _);
            }

            foreach (var acc in configured.Values)
            {
                var r = _rt.GetOrAdd(acc.Id, id => new Runtime(id));
                if (!acc.IsEnabled)
                {
                    r.RetryCts?.Cancel();
                    if (r.Handle >= 0) { try { await _engine.SetRegistrationAsync(r.Handle, false); } catch { } }
                    SetState(r, RegistrationState.Disabled, 0, null);
                    continue;
                }
                var fp = Fingerprint(acc);
                if (r.Handle >= 0 && fp == r.ConfigFingerprint && r.State != RegistrationState.Disabled) continue;
                r.AuthFailures = 0;
                r.Backoff.Reset();
                await AttachAsync(acc, r);
            }
        }
        finally { _syncGate.Release(); }
    }

    private async Task AttachAsync(SipAccount acc, Runtime r)
    {
        var password = await _credentials.GetAsync(acc.CredentialKey);
        if (string.IsNullOrEmpty(password))
        {
            SetState(r, RegistrationState.AuthFailed, 0, "missing-password");
            return;
        }
        var turn = acc.TurnServer is null ? null : await _credentials.GetAsync(acc.TurnCredentialKey);
        var cfg = SipUriUtil.BuildConfig(acc, password, turn, _device.InstanceId);
        try
        {
            SetState(r, RegistrationState.Registering, 0, null);
            if (r.Handle >= 0) await _engine.ModifyAccountAsync(r.Handle, cfg);
            else r.Handle = await _engine.AddAccountAsync(cfg);
            r.ConfigFingerprint = Fingerprint(acc);
            await _engine.SetRegistrationAsync(r.Handle, true);
        }
        catch (Exception ex)
        {
            _log.LogWarning("Account {Account} could not be added/registered: {Error}", acc.Id, ex.Message);
            SetState(r, RegistrationState.Failed, 0, ex.Message);
            ScheduleRetry(r);
        }
        finally
        {
            password = null; // the native copy lives inside PJSUA's pool only
        }
    }

    private void OnEngineEvent(object? sender, SipEngineEvent e)
    {
        switch (e)
        {
            case RegistrationChangedEvent reg:
                HandleRegistration(reg);
                break;
            case MwiEvent mwi:
                var r = _rt.Values.FirstOrDefault(x => x.Handle == mwi.AccountHandle);
                if (r is not null)
                {
                    r.Voicemails = mwi.NewMessages;
                    StatusChanged?.Invoke(this, ToStatus(r));
                    _ = FillVoicemailNumberAsync(r.Id, mwi.MessageAccount);
                }
                break;
        }
    }

    /// <summary>An account without a voicemail number takes it from the PBX's Message-Account (as the Mac does).</summary>
    private async Task FillVoicemailNumberAsync(Guid accountId, string? messageAccount)
    {
        try
        {
            var acc = _accounts.Find(accountId);
            if (acc is null || !string.IsNullOrWhiteSpace(acc.VoicemailNumber)) return;
            if (MessageAccount.VoicemailNumber(messageAccount, acc.Username) is not { } number) return;
            if (await _accounts.FillVoicemailNumberAsync(accountId, number))
                _log.LogInformation("Voicemail number {Number} taken from the PBX (Message-Account)", number);
        }
        catch (Exception ex) { _log.LogError(ex, "Saving the voicemail number failed"); }
    }

    private void HandleRegistration(RegistrationChangedEvent e)
    {
        var r = _rt.Values.FirstOrDefault(x => x.Handle == e.AccountHandle);
        if (r is null) return;
        var acc = _accounts.Find(r.Id);
        if (acc is null) return;

        if (e.IsActive)
        {
            r.AuthFailures = 0;
            r.Backoff.Reset();
            var was = r.State;
            SetState(r, RegistrationState.Registered, e.StatusCode, null);
            if (was != RegistrationState.Registered)
                _events.Publish(AppEventNames.AccountRegistered, new Dictionary<string, string?> { ["accountId"] = r.Id.ToString(), ["account"] = acc.DisplayName });
            return;
        }

        if (e.StatusCode / 100 == 2)
        {
            // successful un-REGISTER
            SetState(r, acc.IsEnabled ? RegistrationState.Unregistered : RegistrationState.Disabled, e.StatusCode, null);
            return;
        }

        var wasRegistered = r.State == RegistrationState.Registered;
        switch (e.StatusCode)
        {
            case 401 or 407 or 403:
                r.AuthFailures++;
                SetState(r, RegistrationState.AuthFailed, e.StatusCode, e.Reason);
                if (r.AuthFailures < ExponentialBackoff.MaxAuthFailures) ScheduleRetry(r, TimeSpan.FromSeconds(30));
                else _log.LogWarning("Account {Account}: authentication failed {Count} times - stopped retrying (Fail2Ban protection)", r.Id, r.AuthFailures);
                break;
            case 404:
                SetState(r, RegistrationState.Failed, e.StatusCode, e.Reason);
                break;
            default:
                SetState(r, RegistrationState.Unreachable, e.StatusCode, e.Reason);
                ScheduleRetry(r);
                break;
        }
        if (wasRegistered)
            _events.Publish(AppEventNames.AccountDisconnected, new Dictionary<string, string?> { ["accountId"] = r.Id.ToString(), ["account"] = acc.DisplayName, ["code"] = e.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture) });
    }

    private void ScheduleRetry(Runtime r, TimeSpan? fixedDelay = null)
    {
        r.RetryCts?.Cancel();
        var cts = r.RetryCts = new CancellationTokenSource();
        var delay = fixedDelay ?? r.Backoff.Next();
        _log.LogInformation("Account {Account}: retry registration in {Delay}", r.Id, delay);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, cts.Token);
                if (cts.IsCancellationRequested || !_engine.IsRunning) return;
                var acc = _accounts.Find(r.Id);
                if (acc is null || !acc.IsEnabled) return;
                if (r.Handle < 0) { await AttachAsync(acc, r); return; }
                SetState(r, RegistrationState.Registering, r.LastCode, null);
                await _engine.SetRegistrationAsync(r.Handle, true);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log.LogWarning(ex, "Registration retry failed"); ScheduleRetry(r); }
        });
    }

    private void SetState(Runtime r, RegistrationState state, int code, string? message)
    {
        var changed = r.State != state || r.LastCode != code;
        r.State = state; r.LastCode = code; r.Message = message; r.ChangedAt = DateTimeOffset.UtcNow;
        if (changed) StatusChanged?.Invoke(this, ToStatus(r));
    }

    private static AccountStatus ToStatus(Runtime r) => new(r.Id, r.State, r.LastCode, r.Message, r.ChangedAt, r.Voicemails);

    private static string Fingerprint(SipAccount a) => string.Join('|', a.Username, a.AuthUsername, a.Domain, a.Registrar, a.OutboundProxy, a.Realm,
        a.Port, a.Transport, a.RegistrationExpirySeconds, a.KeepAliveSeconds, a.Srtp, a.IceEnabled, a.Nat, a.TurnServer, a.IpVersion,
        string.Join(',', a.StunServers), a.DisplayName, a.UpdatedAt.UtcTicks);

    public void Dispose()
    {
        foreach (var r in _rt.Values) r.RetryCts?.Cancel();
        _syncGate.Dispose();
    }
}
