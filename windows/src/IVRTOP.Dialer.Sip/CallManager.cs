using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Calls;
using IVRTOP.Dialer.Core.Events;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Core.Policies;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.Sip;

/// <summary>
/// Orchestrates calls: user commands → engine; engine events → <see cref="CallStateMachine"/> (the only
/// source of truth) → history, ringer, integration events. Engine events arrive on the SIP event-pump
/// thread; public events are raised on that thread too (ViewModels marshal to the UI thread).
/// </summary>
public sealed class CallManager : ICallManager, IDisposable
{
    private readonly ISipEngine _engine;
    private readonly CallStateMachine _fsm;
    private readonly IRegistrationManager _registration;
    private readonly ISipAccountManager _accounts;
    private readonly IContactsRepository _contacts;
    private readonly ICallHistoryRepository _history;
    private readonly IBlockListRepository _blocks;
    private readonly ISettingsStore _settings;
    private readonly IAudioDeviceManager _audio;
    private readonly IAppEventHub _events;
    private readonly ILogger<CallManager> _log;
    private readonly Dictionary<Guid, string> _pendingDtmf = [];
    private readonly Dictionary<Guid, string> _recordingTemp = [];
    private Guid? _focused;

    public event EventHandler<CallSession>? CallAdded;
    public event EventHandler<CallSession>? CallUpdated;
    public event EventHandler<CallSession>? CallRemoved;
    public event EventHandler<CallSession>? IncomingCall;

    public CallManager(ISipEngine engine, ICallStateMachine fsm, IRegistrationManager registration, ISipAccountManager accounts,
        IContactsRepository contacts, ICallHistoryRepository history, IBlockListRepository blocks, ISettingsStore settings,
        IAudioDeviceManager audio, IAppEventHub events, ILogger<CallManager> log)
    {
        _engine = engine; _fsm = (CallStateMachine)fsm; _registration = registration; _accounts = accounts; _contacts = contacts;
        _history = history; _blocks = blocks; _settings = settings; _audio = audio; _events = events; _log = log;
        _engine.EventRaised += OnEngineEvent;
        _fsm.StateChanged += OnStateChanged;
    }

    public IReadOnlyList<CallSession> Calls => _fsm.ActiveCalls;
    public CallSession? FocusedCall => _focused is { } id ? _fsm.Find(id) is { IsTerminal: false } s ? s : FirstCall : FirstCall;
    private CallSession? FirstCall => Calls.Count > 0 ? Calls[0] : null;

    // ======================= outgoing =======================
    public async Task<CallSession> DialAsync(string destination, Guid? accountId = null, string? displayName = null)
    {
        var target = PhoneNumberNormalizer.Parse(destination);
        if (target.Kind is DialTargetKind.Empty or DialTargetKind.Invalid)
            throw new ArgumentException("invalid-number", nameof(destination));

        var account = (accountId is { } id ? _accounts.Find(id) : null) ?? _accounts.DefaultAccount
            ?? throw new InvalidOperationException("no-account");
        if (!account.AllowOutgoing) throw new InvalidOperationException("outgoing-disabled");
        if (!_registration.TryGetEngineHandle(account.Id, out var accHandle))
            throw new InvalidOperationException("account-not-ready");

        var cc = _settings.Current.DefaultCountryCode;
        var uri = SipUriUtil.BuildDestination(target, account, cc);
        var contact = target.Kind == DialTargetKind.SipUri ? null : await _contacts.FindByNumberAsync(target.Value);

        var session = _fsm.Create(CallDirection.Outgoing, account.Id, uri, target.Kind == DialTargetKind.SipUri ? target.Value : target.Value.Split(',')[0],
            displayName ?? contact?.DisplayName);
        session.ContactId = contact?.Id;
        session.ContactPhotoPath = contact?.PhotoPath;
        var comma = target.Value.IndexOf(',');
        if (comma > 0) lock (_pendingDtmf) _pendingDtmf[session.Id] = target.Value[comma..];

        // Auto-hold the current live call (call-waiting / second line behaviour).
        foreach (var other in Calls.Where(c => c.Id != session.Id && c.State == CallState.Active))
            await SafeAsync(() => _engine.SetHoldAsync(other.EngineCallHandle, true), "auto-hold");

        _fsm.TryFire(session.Id, CallTrigger.Dial);
        _focused = session.Id;
        CallAdded?.Invoke(this, session);
        session.HistoryRecordId = await _history.AddAsync(ToRecord(session));

        try
        {
            var ppi = CallerIdRules.PreferredIdentity(account);
            var handle = await _engine.MakeCallAsync(accHandle, uri,
                ppi is null ? null : new Dictionary<string, string> { [CallerIdRules.HeaderName] = ppi });
            _fsm.BindEngineHandle(session, handle);
        }
        catch (Exception ex)
        {
            _log.LogWarning("Dial failed: {Error}", ex.Message);
            session.EndReason = ex.Message;
            _fsm.TryFire(session.Id, CallTrigger.Disconnected, 500, ex.Message);
            throw;
        }
        return session;
    }

    // ======================= commands =======================
    public async Task AnswerAsync(Guid sessionId)
    {
        var s = Require(sessionId);
        if (s.State != CallState.IncomingRinging) return;
        await _audio.StopRingingAsync();
        foreach (var other in Calls.Where(c => c.Id != s.Id && c.State == CallState.Active))
            await SafeAsync(() => _engine.SetHoldAsync(other.EngineCallHandle, true), "auto-hold");
        _fsm.TryFire(s.Id, CallTrigger.Answer);
        _focused = s.Id;
        await _engine.AnswerAsync(s.EngineCallHandle, 200);
    }

    public async Task RejectAsync(Guid sessionId, bool toVoicemail = false)
    {
        var s = Require(sessionId);
        if (s.State != CallState.IncomingRinging) return;
        s.HangupRequestedLocally = true;
        var acc = _accounts.Find(s.AccountId);
        if (toVoicemail && acc?.VoicemailNumber is { Length: > 0 } vm)
        {
            await _engine.RedirectAsync(s.EngineCallHandle, SipUriUtil.BuildDestination(PhoneNumberNormalizer.Parse(vm), acc, _settings.Current.DefaultCountryCode));
        }
        else
        {
            _fsm.TryFire(s.Id, CallTrigger.Hangup);
            await _engine.HangupAsync(s.EngineCallHandle, 603, "Decline");
        }
        await StopRingerIfIdleAsync();
    }

    public async Task SilenceRingerAsync(Guid sessionId)
    {
        var s = Require(sessionId);
        s.RingerSilenced = true;
        await StopRingerIfIdleAsync();
        CallUpdated?.Invoke(this, s);
    }

    public async Task HangupAsync(Guid sessionId)
    {
        var s = Require(sessionId);
        if (s.IsTerminal) return;
        s.HangupRequestedLocally = true;
        _fsm.TryFire(s.Id, CallTrigger.Hangup);
        if (s.EngineCallHandle >= 0) await _engine.HangupAsync(s.EngineCallHandle, s.State == CallState.IncomingRinging ? 603 : 0);
    }

    public async Task HangupAllAsync()
    {
        foreach (var c in Calls) await SafeAsync(() => HangupAsync(c.Id), "hangup-all");
    }

    public Task SetHoldAsync(Guid sessionId, bool hold)
    {
        var s = Require(sessionId);
        if (hold && s.State is not (CallState.Active or CallState.RemoteHold)) return Task.CompletedTask;
        if (!hold && s.State != CallState.LocalHold) return Task.CompletedTask;
        return _engine.SetHoldAsync(s.EngineCallHandle, hold); // state follows the media event
    }

    public async Task SetMuteAsync(Guid sessionId, bool mute)
    {
        var s = Require(sessionId);
        await _engine.SetMuteAsync(s.EngineCallHandle, mute);
        s.IsMuted = mute;
        CallUpdated?.Invoke(this, s);
    }

    public Task SendDtmfAsync(Guid sessionId, string digits)
    {
        var s = Require(sessionId);
        if (!s.IsLive) return Task.CompletedTask;
        var mode = _accounts.Find(s.AccountId)?.Dtmf ?? DtmfMode.Rfc4733;
        return _engine.SendDtmfAsync(s.EngineCallHandle, digits, mode == DtmfMode.Auto ? DtmfMode.Rfc4733 : mode);
    }

    public async Task BlindTransferAsync(Guid sessionId, string destination)
    {
        var s = Require(sessionId);
        var acc = _accounts.Find(s.AccountId) ?? throw new InvalidOperationException("no-account");
        var target = PhoneNumberNormalizer.Parse(destination);
        if (target.Kind is DialTargetKind.Empty or DialTargetKind.Invalid) throw new ArgumentException("invalid-number");
        _fsm.TryFire(s.Id, CallTrigger.TransferStarted);
        await _engine.BlindTransferAsync(s.EngineCallHandle, SipUriUtil.BuildDestination(target, acc, _settings.Current.DefaultCountryCode));
    }

    public async Task<CallSession> StartConsultationAsync(Guid sessionId, string destination)
    {
        var original = Require(sessionId);
        if (original.State == CallState.Active) await _engine.SetHoldAsync(original.EngineCallHandle, true);
        var consult = await DialAsync(destination, original.AccountId);
        consult.ConsultationOf = original.Id;
        return consult;
    }

    public async Task CompleteAttendedTransferAsync(Guid originalSessionId, Guid consultSessionId)
    {
        var a = Require(originalSessionId);
        var b = Require(consultSessionId);
        _fsm.TryFire(a.Id, CallTrigger.TransferStarted);
        await _engine.AttendedTransferAsync(a.EngineCallHandle, b.EngineCallHandle);
    }

    public async Task AnswerTransferRequestAsync(Guid sessionId, bool accept)
    {
        var original = Require(sessionId);
        if (original.TransferRequestTarget is not { } target) return;
        original.TransferRequestTarget = null;
        CallUpdated?.Invoke(this, original);
        if (!accept)
        {
            await _engine.AnswerTransferRequestAsync(original.EngineCallHandle, false);
            return;
        }

        // the user chose: the engine holds this call and calls the target; the transferor ends this call when it answers
        var session = _fsm.Create(CallDirection.Outgoing, original.AccountId, target, SipUriUtil.UserPart(target), null);
        _fsm.TryFire(session.Id, CallTrigger.Dial);
        _focused = session.Id;
        CallAdded?.Invoke(this, session);
        session.HistoryRecordId = await _history.AddAsync(ToRecord(session));
        try
        {
            var handle = await _engine.AnswerTransferRequestAsync(original.EngineCallHandle, true);
            _fsm.BindEngineHandle(session, handle);
        }
        catch (Exception ex)
        {
            _log.LogWarning("Following the transfer failed: {Error}", ex.Message);
            session.EndReason = ex.Message;
            _fsm.TryFire(session.Id, CallTrigger.Disconnected, 500, ex.Message);
            throw;
        }
    }

    public async Task MergeAsync(IReadOnlyList<Guid> sessionIds)
    {
        var sessions = sessionIds.Select(Require).Where(s => s.IsLive).ToArray();
        if (sessions.Length < 2) return;
        foreach (var s in sessions.Where(x => x.State == CallState.LocalHold))
            await _engine.SetHoldAsync(s.EngineCallHandle, false);
        await _engine.ConferenceAsync(sessions.Select(s => s.EngineCallHandle).ToArray(), join: true);
        var group = Guid.NewGuid();
        foreach (var s in sessions) { s.ConferenceGroup = group; CallUpdated?.Invoke(this, s); }
    }

    public async Task SwapToAsync(Guid sessionId)
    {
        var target = Require(sessionId);
        foreach (var other in Calls.Where(c => c.Id != target.Id && c.State == CallState.Active && c.ConferenceGroup is null))
            await _engine.SetHoldAsync(other.EngineCallHandle, true);
        if (target.State == CallState.LocalHold) await _engine.SetHoldAsync(target.EngineCallHandle, false);
        _focused = target.Id;
        CallUpdated?.Invoke(this, target);
    }

    public async Task StartLocalRecordingAsync(Guid sessionId, string folder)
    {
        var s = Require(sessionId);
        if (!s.IsLive || s.IsRecording) return;
        // PJLIB file APIs use the ANSI code page on Windows: record to an ASCII temp path, move on stop.
        var temp = Path.Combine(Path.GetTempPath(), $"ivrtop-rec-{s.Id:N}.wav");
        await _engine.StartRecordingAsync(s.EngineCallHandle, temp);
        lock (_recordingTemp) _recordingTemp[s.Id] = folder;
        s.IsRecording = true;
        CallUpdated?.Invoke(this, s);
    }

    public async Task StopLocalRecordingAsync(Guid sessionId)
    {
        var s = Require(sessionId);
        if (!s.IsRecording) return;
        await _engine.StopRecordingAsync(s.EngineCallHandle);
        s.IsRecording = false;
        FinalizeRecording(s);
        CallUpdated?.Invoke(this, s);
    }

    public CallQuality GetQuality(Guid sessionId) =>
        _fsm.Find(sessionId) is { IsLive: true } s ? _engine.GetCallQuality(s.EngineCallHandle) : CallQuality.Empty;

    // ======================= engine events =======================
    private async void OnEngineEvent(object? sender, SipEngineEvent e)
    {
        try
        {
            switch (e)
            {
                case IncomingCallEvent inc: await HandleIncomingAsync(inc); break;
                case CallStateEvent cs: HandleCallState(cs); break;
                case CallMediaEvent m: HandleMedia(m); break;
                case TransferStatusEvent t: await HandleTransferAsync(t); break;
                case TransferRequestEvent tr: HandleTransferRequest(tr); break;
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error handling engine event {Event}", e.GetType().Name);
        }
    }

    private async Task HandleIncomingAsync(IncomingCallEvent e)
    {
        if (!_registration.TryGetAccountId(e.AccountHandle, out var accountId) || _accounts.Find(accountId) is not { } account)
        {
            await _engine.HangupAsync(e.CallHandle, 404);
            return;
        }

        // Prefer P-Asserted-Identity (trusted from the PBX) over From.
        var (paiName, paiUri) = SipUriUtil.ParseNameAddr(e.AssertedIdentity);
        var uri = string.IsNullOrEmpty(paiUri) ? e.RemoteUri : paiUri;
        var display = paiName ?? e.RemoteDisplayName;
        var user = SipUriUtil.UserPart(uri);
        var anonymous = BlockListEvaluator.IsAnonymousCaller(user, display);
        var number = anonymous ? "" : PhoneNumberNormalizer.Parse(user).Value;
        var contact = anonymous ? null : await _contacts.FindByNumberAsync(number);

        var settings = _settings.Current;
        var rules = await _blocks.GetAllAsync();
        var recent = await _history.QueryAsync(new CallHistoryFilter(Search: number, From: DateTimeOffset.UtcNow.AddMinutes(-30), Limit: 5));
        var decision = IncomingCallPolicy.Decide(new IncomingContext(account, number, anonymous, contact?.IsFavorite == true,
            Calls.Count(c => c.IsLive), settings.CallWaitingEnabled, DateTimeOffset.UtcNow, TimeZoneInfo.Local,
            recent.Where(r => r.Direction == CallDirection.Incoming).Select(r => r.StartedAt).ToArray()), settings, rules);

        var session = _fsm.Create(CallDirection.Incoming, account.Id, uri, number, contact?.DisplayName ?? display);
        _fsm.BindEngineHandle(session, e.CallHandle);
        session.SipCallId = e.SipCallId;
        session.PbxCallId = e.PbxCallId;
        session.ContactId = contact?.Id;
        session.ContactPhotoPath = contact?.PhotoPath;
        _fsm.TryFire(session.Id, CallTrigger.Incoming);
        _log.LogInformation("Incoming call {Id} on {Account}: decision {Decision} ({Reason})", session.Id, account.Id, decision.Kind, decision.Reason);

        switch (decision.Kind)
        {
            case IncomingDecisionKind.Block:
                session.Outcome = CallOutcome.Blocked;
                session.HangupRequestedLocally = true;
                await _blocks.LogBlockedAsync(number, account.Id);
                await _engine.HangupAsync(e.CallHandle, 603, "Decline");
                session.HistoryRecordId = await _history.AddAsync(ToRecord(session));
                return;
            case IncomingDecisionKind.Reject:
                session.HangupRequestedLocally = true;
                session.HistoryRecordId = await _history.AddAsync(ToRecord(session));
                await _engine.HangupAsync(e.CallHandle, decision.Reason == "busy" ? 486 : 603);
                return;
            case IncomingDecisionKind.RedirectVoicemail or IncomingDecisionKind.Forward when decision.Target is { } t:
                session.HangupRequestedLocally = true;
                session.HistoryRecordId = await _history.AddAsync(ToRecord(session));
                await _engine.RedirectAsync(e.CallHandle, SipUriUtil.BuildDestination(PhoneNumberNormalizer.Parse(t), account, settings.DefaultCountryCode));
                return;
            case IncomingDecisionKind.RingSilently:
                session.IsSilentByPolicy = true;
                session.RingerSilenced = true;
                break;
        }

        session.HistoryRecordId = await _history.AddAsync(ToRecord(session));
        CallAdded?.Invoke(this, session);
        _events.Publish(AppEventNames.CallIncoming, EventData(session, account));
        _events.Publish(AppEventNames.CallRinging, EventData(session, account));

        if (!session.IsSilentByPolicy)
        {
            var otherLive = Calls.Any(c => c.Id != session.Id && c.IsLive);
            await _audio.StartRingingAsync(otherLive ? "call-waiting" : account.RingtoneId);
            IncomingCall?.Invoke(this, session);
        }
    }

    private void HandleCallState(CallStateEvent e)
    {
        var s = _fsm.FindByEngineHandle(e.CallHandle);
        if (s is null) return;
        if (e.SipCallId is not null) s.SipCallId ??= e.SipCallId;

        switch (e.State)
        {
            case SipInviteState.Early when s.Direction == CallDirection.Outgoing:
                _fsm.TryFire(s.Id, e.HasEarlyMedia || e.LastStatusCode == 183 ? CallTrigger.Provisional183 : CallTrigger.Provisional180, e.LastStatusCode);
                break;
            case SipInviteState.Confirmed:
                _fsm.TryFire(s.Id, CallTrigger.Confirmed, e.LastStatusCode);
                break;
            case SipInviteState.Disconnected:
                s.EndReason = e.Reason;
                _fsm.TryFire(s.Id, CallTrigger.Disconnected, e.LastStatusCode, e.Reason);
                break;
        }
    }

    private void HandleMedia(CallMediaEvent e)
    {
        var s = _fsm.FindByEngineHandle(e.CallHandle);
        if (s is null) return;
        if (e.LocalHold) _fsm.TryFire(s.Id, CallTrigger.HoldLocal);
        else if (e.RemoteHold) _fsm.TryFire(s.Id, s.State == CallState.LocalHold ? CallTrigger.ResumeLocal : CallTrigger.RemoteHoldOn);
        else if (e.MediaActive)
        {
            if (s.State == CallState.LocalHold) _fsm.TryFire(s.Id, CallTrigger.ResumeLocal);
            else if (s.State == CallState.RemoteHold) _fsm.TryFire(s.Id, CallTrigger.RemoteHoldOff);
        }
        CallUpdated?.Invoke(this, s);
    }

    private async Task HandleTransferAsync(TransferStatusEvent e)
    {
        var s = _fsm.FindByEngineHandle(e.CallHandle);
        if (s is null || !e.IsFinal) return;
        if (e.StatusCode / 100 == 2)
        {
            s.Outcome = CallOutcome.Transferred;
            await _engine.HangupAsync(s.EngineCallHandle);
        }
        else
        {
            _fsm.TryFire(s.Id, CallTrigger.TransferFailed, e.StatusCode);
            CallUpdated?.Invoke(this, s);
        }
    }

    /// <summary>A received REFER: shown on the call with Transfer / Stay; nothing is dialed before the user chooses.</summary>
    private void HandleTransferRequest(TransferRequestEvent e)
    {
        var s = _fsm.FindByEngineHandle(e.CallHandle);
        if (s is null) return;
        s.TransferRequestTarget = e.TargetUri;
        if (e.TargetUri is null) _log.LogInformation("Transfer request withdrawn");
        else _log.LogInformation("Transfer requested; waiting for the user");
        CallUpdated?.Invoke(this, s);
    }

    // ======================= state changes =======================
    private async void OnStateChanged(object? sender, CallStateChangedEventArgs e)
    {
        var s = e.Session;
        try
        {
            var acc = _accounts.Find(s.AccountId);
            if (e.To == CallState.Active && e.From != CallState.Active && s.AnsweredAt is not null && e.From is not (CallState.LocalHold or CallState.RemoteHold or CallState.Transferring))
            {
                await StopRingerIfIdleAsync();
                if (acc is not null) _events.Publish(AppEventNames.CallAnswered, EventData(s, acc));
                string? dtmf;
                lock (_pendingDtmf) { _pendingDtmf.Remove(s.Id, out dtmf); }
                if (dtmf is not null) _ = SendPausedDtmfAsync(s, dtmf);
            }

            if (e.To == CallState.Ended)
            {
                lock (_pendingDtmf) _pendingDtmf.Remove(s.Id);
                if (s.IsRecording) { s.IsRecording = false; FinalizeRecording(s); }
                await StopRingerIfIdleAsync();
                if (s.HistoryRecordId > 0) await _history.UpdateAsync(ToRecord(s));
                if (acc is not null)
                {
                    var name = s.Outcome switch
                    {
                        CallOutcome.Missed => AppEventNames.CallMissed,
                        CallOutcome.Failed or CallOutcome.Busy or CallOutcome.NoAnswer => AppEventNames.CallFailed,
                        _ => AppEventNames.CallEnded,
                    };
                    _events.Publish(name, EventData(s, acc));
                }
                if (_focused == s.Id) _focused = Calls.Count > 0 ? Calls[0].Id : null;
                CallRemoved?.Invoke(this, s);
                return;
            }
            CallUpdated?.Invoke(this, s);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "State change handling failed for call {Id}", s.Id);
        }
    }

    private async Task SendPausedDtmfAsync(CallSession s, string sequence)
    {
        // ",123,,45" → wait 2s per comma, then send each digit group
        var digits = "";
        foreach (var ch in sequence)
        {
            if (ch == ',')
            {
                if (digits.Length > 0) { await SafeAsync(() => SendDtmfAsync(s.Id, digits), "dtmf"); digits = ""; }
                await Task.Delay(2000);
                if (!s.IsLive) return;
            }
            else digits += ch;
        }
        if (digits.Length > 0) await SafeAsync(() => SendDtmfAsync(s.Id, digits), "dtmf");
    }

    private async Task StopRingerIfIdleAsync()
    {
        if (!Calls.Any(c => c.State == CallState.IncomingRinging && !c.RingerSilenced))
            await _audio.StopRingingAsync();
    }

    private void FinalizeRecording(CallSession s)
    {
        string? folder;
        lock (_recordingTemp) { _recordingTemp.Remove(s.Id, out folder); }
        var temp = Path.Combine(Path.GetTempPath(), $"ivrtop-rec-{s.Id:N}.wav");
        if (folder is null || !File.Exists(temp)) return;
        try
        {
            Directory.CreateDirectory(folder);
            var safeNumber = string.Concat(s.RemoteNumber.Where(char.IsLetterOrDigit));
            var dest = Path.Combine(folder, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{(s.Direction == CallDirection.Incoming ? "in" : "out")}_{safeNumber}.wav");
            File.Move(temp, dest, overwrite: false);
        }
        catch (Exception ex) { _log.LogWarning(ex, "Could not move local recording"); }
    }

    private CallSession Require(Guid id) => _fsm.Find(id) ?? throw new InvalidOperationException("call-not-found");

    private async Task SafeAsync(Func<Task> f, string what)
    {
        try { await f(); } catch (Exception ex) { _log.LogWarning("{What} failed: {Error}", what, ex.Message); }
    }

    private static CallRecord ToRecord(CallSession s) => new()
    {
        Id = s.HistoryRecordId,
        SipCallId = s.SipCallId,
        PbxUniqueId = s.PbxCallId,
        AccountId = s.AccountId,
        Direction = s.Direction,
        Outcome = s.State == CallState.Ended ? s.Outcome : s.Outcome == CallOutcome.Blocked ? CallOutcome.Blocked : CallOutcome.Unknown,
        RemoteNumber = s.RemoteNumber,
        RemoteDisplayName = s.RemoteDisplayName,
        ContactId = s.ContactId,
        StartedAt = s.CreatedAt,
        AnsweredAt = s.AnsweredAt,
        EndedAt = s.EndedAt ?? (s.Outcome == CallOutcome.Blocked ? s.CreatedAt : null),
        SipStatusCode = s.LastSipStatus,
        EndReason = s.EndReason,
        Seen = s.Direction == CallDirection.Outgoing,
    };

    private static Dictionary<string, string?> EventData(CallSession s, SipAccount acc) => new()
    {
        ["callId"] = s.Id.ToString(),
        ["sipCallId"] = s.SipCallId,
        ["direction"] = s.Direction == CallDirection.Incoming ? "in" : "out",
        ["remote"] = s.RemoteNumber,
        ["name"] = s.RemoteDisplayName,
        ["accountId"] = acc.Id.ToString(),
        ["account"] = acc.DisplayName,
        ["accountUser"] = acc.Username,
        ["outcome"] = s.Outcome.ToString(),
        ["durationSec"] = ((int)s.Elapsed.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    public void Dispose()
    {
        _engine.EventRaised -= OnEngineEvent;
        _fsm.StateChanged -= OnStateChanged;
    }
}
