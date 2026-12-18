using System.Threading.Channels;
using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Core.Infrastructure;
using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;
using IVRTOP.Dialer.Native;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.Sip.Engine;

public sealed class SipEngineException(string operation, int status)
    : Exception($"{operation} failed: {NativeMethods.ErrorText(status)} ({status})")
{
    public int Status { get; } = status;
}

/// <summary>
/// ISipEngine over ivrtop_sip.dll (PJSUA).
/// Threads:
///   PJSIP worker threads → NativeCallbacks → this (INativeSipSink) → Channel (non-blocking)
///   Event pump thread    → EventRaised subscribers (RegistrationManager, CallManager, ...)
///   Engine worker thread → all native commands
/// Nothing here ever touches the UI thread.
/// </summary>
public sealed class PjsipEngine(ILogger<PjsipEngine> logger) : ISipEngine, INativeSipSink
{
    private readonly ILogger _sipLog = logger;
    private EngineWorker? _worker;
    private Channel<SipEngineEvent>? _events;
    private Task? _pump;
    private readonly Dictionary<int, (ulong Tx, ulong Rx, DateTime At)> _byteCounters = [];

    public bool IsRunning { get; private set; }
    public string EngineVersion { get; private set; } = "";
    public event EventHandler<SipEngineEvent>? EventRaised;

    public async Task StartAsync(SipEngineOptions options, CancellationToken ct = default)
    {
        if (IsRunning) return;
        if (!NativeMethods.IsAvailable(out var problem))
            throw new InvalidOperationException($"SIP engine unavailable: {problem}");

        _events = Channel.CreateUnbounded<SipEngineEvent>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        _pump = Task.Factory.StartNew(PumpAsync, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        _worker = new EngineWorker("ivr-sip-engine");
        NativeCallbacks.Attach(this);

        await _worker.InvokeAsync(() =>
        {
            using var a = new Utf8Arena();
            var cfg = new IvrInitConfig
            {
                UserAgent = a.Add(options.UserAgent),
                LogLevel = options.LogLevel,
                LogFile = a.Add(options.LogFilePath),
                EnableIpv6 = options.EnableIpv6 ? 1 : 0,
                SipPort = options.SipPort,
                NameServers = a.Add(options.NameServers.Count > 0 ? string.Join(',', options.NameServers) : null),
                StunServers = a.Add(options.StunServers.Count > 0 ? string.Join(',', options.StunServers) : null),
                AudioFlags = AudioFlags(options.Audio),
                EcTailMs = options.Audio.EchoTailMs,
                ClockRate = 16000,
                MaxCalls = 8,
            };
            var cb = NativeCallbacks.Create();
            unsafe
            {
                Check("ivr_init", NativeMethods.Init(&cfg, &cb));
                // a received REFER waits for the user (nothing is dialed before; CLAUDE.md rule 4)
                Check("ivr_set_transfer_request_handler", NativeMethods.SetTransferRequestHandler(NativeCallbacks.TransferRequestHandler));
            }
        });

        EngineVersion = NativeMethods.EngineVersion();
        IsRunning = true;
        logger.LogInformation("SIP engine started: pjsip {Version}", EngineVersion);
    }

    public async Task StopAsync()
    {
        if (!IsRunning || _worker is null) return;
        IsRunning = false;
        try { await _worker.InvokeAsync(() => NativeMethods.Shutdown()).WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (Exception ex) { logger.LogWarning(ex, "SIP engine shutdown did not complete cleanly"); }
        NativeCallbacks.Detach();
        _events?.Writer.TryComplete();
        if (_pump is not null) await _pump.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        _worker.Dispose();
        _worker = null;
        logger.LogInformation("SIP engine stopped");
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    // ---------------- accounts ----------------
    public Task<int> AddAccountAsync(SipAccountConfig config) => Run("account_add", () =>
    {
        using var a = new Utf8Arena();
        var c = ToNative(config, a);
        int id;
        unsafe { Check("ivr_account_add", NativeMethods.AccountAdd(&c, out id)); }
        return id;
    });

    public Task ModifyAccountAsync(int handle, SipAccountConfig config) => Run("account_modify", () =>
    {
        using var a = new Utf8Arena();
        var c = ToNative(config, a);
        unsafe { Check("ivr_account_modify", NativeMethods.AccountModify(handle, &c)); }
        return 0;
    });

    public Task RemoveAccountAsync(int handle) => Run("account_remove", () => NativeMethods.AccountRemove(handle));
    public Task SetRegistrationAsync(int accountHandle, bool renew) => Run("set_registration", () => Check("ivr_account_set_registration", NativeMethods.AccountSetRegistration(accountHandle, renew ? 1 : 0)));

    // ---------------- calls ----------------
    public Task<int> MakeCallAsync(int accountHandle, string destinationUri, IReadOnlyDictionary<string, string>? headers = null) => Run("call_make", () =>
    {
        string? h = headers is { Count: > 0 }
            ? string.Join('\n', headers.Where(kv => kv.Key.StartsWith("X-", StringComparison.OrdinalIgnoreCase)
                                                  || kv.Key.Equals(CallerIdRules.HeaderName, StringComparison.OrdinalIgnoreCase))
                                       .Where(kv => !kv.Key.Contains('\n') && !kv.Value.Contains('\n') && !kv.Value.Contains('\r'))
                                       .Select(kv => $"{kv.Key}: {kv.Value}"))
            : null;
        Check("ivr_call_make", NativeMethods.CallMake(accountHandle, destinationUri, h, out var callId));
        lock (_byteCounters) _byteCounters.Remove(callId);
        return callId;
    });

    public Task AnswerAsync(int call, int statusCode = 200) => Run("answer", () => Check("ivr_call_answer", NativeMethods.CallAnswer(call, statusCode)));
    public Task RingingAsync(int call) => Run("ringing", () => Check("ivr_call_answer(180)", NativeMethods.CallAnswer(call, 180)));
    public Task HangupAsync(int call, int statusCode = 0, string? reason = null) => Run("hangup", () => NativeMethods.CallHangup(call, statusCode, reason));
    public Task RedirectAsync(int call, string targetUri) => Run("redirect", () => Check("ivr_call_redirect", NativeMethods.CallRedirect(call, targetUri)));
    public Task SetHoldAsync(int call, bool hold) => Run("hold", () => Check("ivr_call_set_hold", NativeMethods.CallSetHold(call, hold ? 1 : 0)));
    public Task SendDtmfAsync(int call, string digits, DtmfMode mode) => Run("dtmf", () => Check("ivr_call_send_dtmf", NativeMethods.CallSendDtmf(call, digits, mode switch
    {
        DtmfMode.SipInfo => 1,
        DtmfMode.InBand => 2,
        _ => 0,
    })));
    public Task<int> AnswerTransferRequestAsync(int call, bool accept) => Run("xfer_answer", () =>
    {
        Check("ivr_call_answer_transfer", NativeMethods.CallAnswerTransfer(call, accept ? 1 : 0, out var newCall));
        if (newCall >= 0) lock (_byteCounters) _byteCounters.Remove(newCall);
        return newCall;
    });

    public Task BlindTransferAsync(int call, string targetUri) => Run("xfer", () => Check("ivr_call_transfer", NativeMethods.CallTransfer(call, targetUri)));
    public Task AttendedTransferAsync(int call, int consult) => Run("xfer_replaces", () => Check("ivr_call_transfer_replaces", NativeMethods.CallTransferReplaces(call, consult)));
    public Task SetMuteAsync(int call, bool mute) => Run("mute", () => Check("ivr_call_set_mute", NativeMethods.CallSetMute(call, mute ? 1 : 0)));

    public Task ConferenceAsync(IReadOnlyList<int> calls, bool join) => Run("conference", () =>
    {
        var arr = calls.ToArray();
        unsafe { fixed (int* p = arr) Check("ivr_call_conference", NativeMethods.CallConference(p, arr.Length, join ? 1 : 0)); }
        return 0;
    });

    public Task StartRecordingAsync(int call, string wavPath) => Run("record_start", () => Check("ivr_call_record_start", NativeMethods.CallRecordStart(call, wavPath)));
    public Task StopRecordingAsync(int call) => Run("record_stop", () => NativeMethods.CallRecordStop(call));

    /// <summary>Synchronous but cheap (reads cached RTCP counters); safe from a UI timer.</summary>
    public CallQuality GetCallQuality(int call)
    {
        if (!IsRunning) return CallQuality.Empty;
        IvrCallStats s;
        unsafe { if (NativeMethods.CallGetStats(call, &s) != 0 || s.Valid == 0) return CallQuality.Empty; }

        double txKbps = 0, rxKbps = 0;
        var now = DateTime.UtcNow;
        lock (_byteCounters)
        {
            if (_byteCounters.TryGetValue(call, out var prev))
            {
                var secs = (now - prev.At).TotalSeconds;
                if (secs > 0.2)
                {
                    txKbps = (s.TxBytes - prev.Tx) * 8 / 1000.0 / secs;
                    rxKbps = (s.RxBytes - prev.Rx) * 8 / 1000.0 / secs;
                }
            }
            _byteCounters[call] = (s.TxBytes, s.RxBytes, now);
        }
        var total = s.RxPackets + s.RxLost;
        var loss = total == 0 ? 0 : s.RxLost * 100.0 / total;
        return new CallQuality(s.CodecName, s.ClockRate, s.RttMs, s.JitterMs, loss, txKbps, rxKbps, s.SrtpActive != 0,
            CallQuality.EstimateMosX10(s.RttMs, s.JitterMs, loss));
    }

    // ---------------- audio ----------------
    public IReadOnlyList<EngineAudioDevice> GetAudioDevices()
    {
        if (!IsRunning) return [];
        var list = new List<EngineAudioDevice>();
        var count = NativeMethods.AudioDevCount();
        for (var i = 0; i < count; i++)
        {
            IvrAudioDevice d;
            unsafe { if (NativeMethods.AudioDevInfo(i, &d) != 0) continue; }
            list.Add(new EngineAudioDevice(d.Index, d.NameText, d.DriverText, d.InputCount, d.OutputCount, false, false));
        }
        return list;
    }

    public Task RefreshAudioDevicesAsync() => Run("audio_refresh", () => NativeMethods.AudioRefresh());
    public Task SetAudioDevicesAsync(int capture, int playback) => Run("audio_set", () => Check("ivr_audio_set_devices", NativeMethods.AudioSetDevices(capture, playback)));
    public Task ApplyAudioProcessingAsync(AudioSettings s) => Run("audio_proc", () => Check("ivr_audio_set_processing", NativeMethods.AudioSetProcessing(AudioFlags(s), s.EchoTailMs)));
    public double GetCaptureLevel() => IsRunning ? NativeMethods.AudioCaptureLevel() / 255.0 : 0;
    public Task StartEchoTestAsync() => Run("echo_on", () => NativeMethods.AudioEchoTest(1));
    public Task StopEchoTestAsync() => Run("echo_off", () => NativeMethods.AudioEchoTest(0));

    public Task SetCodecPrioritiesAsync(IEnumerable<CodecPreference> codecs) => Run("codecs", () =>
    {
        foreach (var c in codecs)
        {
            var st = NativeMethods.CodecSetPriority(c.Name, c.Enabled ? Math.Clamp(c.Priority, 1, 255) : 0);
            if (st != 0) logger.LogDebug("Codec {Codec} not available in this build ({Err})", c.Name, NativeMethods.ErrorText(st));
        }
        return 0;
    });

    // ---------------- presence ----------------
    public Task<int> SubscribePresenceAsync(int accountHandle, string uri) => Run("buddy_add", () =>
    {
        Check("ivr_buddy_add", NativeMethods.BuddyAdd(uri, out var id));
        return id;
    });

    public Task UnsubscribePresenceAsync(int buddy) => Run("buddy_del", () => NativeMethods.BuddyRemove(buddy));

    public Task HandleNetworkChangeAsync() => Run("ip_change", () => NativeMethods.HandleIpChange());

    // ---------------- INativeSipSink (PJSIP threads: enqueue only!) ----------------
    void INativeSipSink.RegState(int accId, int code, string reason, int expires, bool active) =>
        Post(new RegistrationChangedEvent(accId, code, reason, expires, active));

    void INativeSipSink.IncomingCall(int accId, int callId, string remoteInfo, string sipCallId, string pai, string alertInfo, string pbxCallId)
    {
        var (display, uri) = SipUriUtil.ParseNameAddr(remoteInfo);
        Post(new IncomingCallEvent(accId, callId, uri, display, NullIfEmpty(sipCallId), NullIfEmpty(pai), NullIfEmpty(alertInfo), NullIfEmpty(pbxCallId)));
    }

    void INativeSipSink.CallState(int callId, int state, int lastStatus, string reason, bool earlyMedia, string sipCallId, string remoteInfo)
    {
        if (state == (int)SipInviteState.Disconnected) lock (_byteCounters) _byteCounters.Remove(callId);
        Post(new CallStateEvent(callId, (SipInviteState)state, lastStatus, reason, earlyMedia, NullIfEmpty(sipCallId), NullIfEmpty(remoteInfo)));
    }

    void INativeSipSink.CallMediaState(int callId, bool active, bool localHold, bool remoteHold) => Post(new CallMediaEvent(callId, active, localHold, remoteHold));
    void INativeSipSink.Dtmf(int callId, char digit) => Post(new DtmfReceivedEvent(callId, digit));
    void INativeSipSink.Mwi(int accId, int newMsgs, int oldMsgs, string messageAccount) =>
        Post(new MwiEvent(accId, newMsgs, oldMsgs, NullIfEmpty(messageAccount)));
    void INativeSipSink.BuddyState(int buddyId, int state, string note) => Post(new PresenceEvent(buddyId, (BlfState)state, note));
    void INativeSipSink.TransferStatus(int callId, int code, bool final) => Post(new TransferStatusEvent(callId, code, final));
    void INativeSipSink.TransferRequest(int callId, string targetUri) => Post(new TransferRequestEvent(callId, NullIfEmpty(targetUri)));

    void INativeSipSink.Log(int level, string message)
    {
        // PJSIP log lines may contain SIP messages: always redact before they reach any sink.
        var lvl = level switch { <= 1 => LogLevel.Error, 2 => LogLevel.Warning, 3 => LogLevel.Information, _ => LogLevel.Debug };
        if (_sipLog.IsEnabled(lvl)) _sipLog.Log(lvl, "[pjsip] {Message}", LogRedactor.Redact(message.TrimEnd()));
    }

    // ---------------- helpers ----------------
    private void Post(SipEngineEvent e) => _events?.Writer.TryWrite(e);

    private async Task PumpAsync()
    {
        var reader = _events!.Reader;
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var e))
            {
                try { EventRaised?.Invoke(this, e); }
                catch (Exception ex) { logger.LogError(ex, "Unhandled exception in SIP event handler for {Event}", e.GetType().Name); }
            }
        }
    }

    private Task<T> Run<T>(string op, Func<T> f)
    {
        if (!IsRunning || _worker is null) return Task.FromException<T>(new InvalidOperationException($"SIP engine not running ({op})"));
        return _worker.InvokeAsync(f);
    }

    private static int Check(string op, int status)
    {
        if (status != 0) throw new SipEngineException(op, status);
        return status;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;

    private static int AudioFlags(AudioSettings s) =>
        (s.EchoCancellation ? 1 : 0) | (s.NoiseSuppression ? 2 : 0) | (s.AutoGainControl ? 4 : 0) | (s.VoiceActivityDetection ? 8 : 0);

    private static IvrAccountConfig ToNative(SipAccountConfig c, Utf8Arena a) => new()
    {
        IdUri = a.Add(c.IdUri),
        RegistrarUri = a.Add(c.RegistrarUri),
        ProxyUri = a.Add(c.OutboundProxyUri),
        AuthUsername = a.Add(c.AuthUsername),
        Realm = a.Add(c.Realm),
        Password = a.Add(c.Password, secret: true),
        Transport = c.Transport switch { SipTransport.Udp => 1, SipTransport.Tcp => 2, SipTransport.Tls => 3, _ => 0 },
        RegExpires = c.RegistrationExpirySeconds,
        KeepAlive = c.KeepAliveSeconds,
        Srtp = (int)c.Srtp,
        SrtpSecureSignaling = c.SecureSignalingRequired ? 1 : 0,
        Ice = c.IceEnabled ? 1 : 0,
        RtcpMux = c.RtcpMux ? 1 : 0,
        IpVersion = (int)c.IpVersion,
        TurnServer = a.Add(c.TurnServer),
        TurnUsername = a.Add(c.TurnUsername),
        TurnPassword = a.Add(c.TurnPassword, secret: true),
        UseStun = c.StunServers.Count > 0 ? 1 : 0,
        RegisterOnAdd = c.RegisterOnAdd ? 1 : 0,
        Mwi = c.SubscribeMwi ? 1 : 0,
        RegContactParams = a.Add(c.ContactParams),
    };
}
