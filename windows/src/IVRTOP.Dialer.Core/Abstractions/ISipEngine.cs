using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Core.Abstractions;

/// <summary>
/// Thin, engine-agnostic contract over the native SIP stack (PJSIP via IVRTOP.Dialer.Native).
/// - Never called from XAML / ViewModels directly: only ICallManager / IRegistrationManager use it.
/// - Every method is safe to call from any thread and never blocks the UI thread
///   (implementations marshal onto the engine worker thread).
/// - Events are raised on the engine event-pump thread, never on a PJSIP thread and never on the UI thread.
/// </summary>
public interface ISipEngine : IAsyncDisposable
{
    bool IsRunning { get; }
    string EngineVersion { get; }

    event EventHandler<SipEngineEvent>? EventRaised;

    Task StartAsync(SipEngineOptions options, CancellationToken ct = default);
    Task StopAsync();

    Task<int> AddAccountAsync(SipAccountConfig config);
    Task ModifyAccountAsync(int accountHandle, SipAccountConfig config);
    Task RemoveAccountAsync(int accountHandle);
    Task SetRegistrationAsync(int accountHandle, bool register);

    Task<int> MakeCallAsync(int accountHandle, string destinationUri, IReadOnlyDictionary<string, string>? headers = null);
    Task AnswerAsync(int callHandle, int statusCode = 200);
    Task RingingAsync(int callHandle);
    Task HangupAsync(int callHandle, int statusCode = 0, string? reason = null);
    Task RedirectAsync(int callHandle, string targetUri);
    Task SetHoldAsync(int callHandle, bool hold);
    Task SendDtmfAsync(int callHandle, string digits, DtmfMode mode);
    Task BlindTransferAsync(int callHandle, string targetUri);
    Task AttendedTransferAsync(int callHandle, int consultCallHandle);
    /// <summary>Answers a received REFER (<see cref="TransferRequestEvent"/>): accept = hold this call and call the target
    /// (returns the new call's handle), else decline (returns -1).</summary>
    Task<int> AnswerTransferRequestAsync(int callHandle, bool accept);
    Task SetMuteAsync(int callHandle, bool mute);
    Task ConferenceAsync(IReadOnlyList<int> callHandles, bool join);
    CallQuality GetCallQuality(int callHandle);

    Task StartRecordingAsync(int callHandle, string wavPath);
    Task StopRecordingAsync(int callHandle);

    IReadOnlyList<EngineAudioDevice> GetAudioDevices();
    Task RefreshAudioDevicesAsync();
    Task SetAudioDevicesAsync(int captureIndex, int playbackIndex);
    Task ApplyAudioProcessingAsync(AudioSettings settings);
    Task SetCodecPrioritiesAsync(IEnumerable<CodecPreference> codecs);
    /// <summary>0..1 signal level of the microphone (for the level meter / mic test).</summary>
    double GetCaptureLevel();
    Task StartEchoTestAsync();
    Task StopEchoTestAsync();

    Task<int> SubscribePresenceAsync(int accountHandle, string uri);
    Task UnsubscribePresenceAsync(int buddyHandle);

    /// <summary>Re-register / refresh transports after a network change (pjsua_handle_ip_change).</summary>
    Task HandleNetworkChangeAsync();
}

public sealed record SipEngineOptions(
    string UserAgent,
    int LogLevel,
    string? LogFilePath,
    bool EnableIpv6,
    int SipPort,
    IReadOnlyList<string> NameServers,
    IReadOnlyList<string> StunServers,
    AudioSettings Audio);

/// <summary>Resolved, engine-ready account configuration. The password is passed only in memory.</summary>
public sealed class SipAccountConfig
{
    public required string IdUri { get; init; }               // "Display" <sip:user@domain>
    public required string RegistrarUri { get; init; }        // sip:domain;transport=tls
    public string? OutboundProxyUri { get; init; }            // sip:proxy;lr;transport=tls
    public required string AuthUsername { get; init; }
    public required string Realm { get; init; }              // "*" = any
    public required string Password { get; init; }
    public SipTransport Transport { get; init; }
    public int RegistrationExpirySeconds { get; init; } = 300;
    public int KeepAliveSeconds { get; init; } = 15;
    public SrtpMode Srtp { get; init; }
    public bool SecureSignalingRequired { get; init; }
    public bool IceEnabled { get; init; }
    public bool RtcpMux { get; init; }
    public IReadOnlyList<string> StunServers { get; init; } = [];
    public string? TurnServer { get; init; }
    public string? TurnUsername { get; init; }
    public string? TurnPassword { get; init; }
    public IpVersionPreference IpVersion { get; init; }
    public bool RegisterOnAdd { get; init; } = true;
    public bool SubscribeMwi { get; init; } = true;
    public string? ContactParams { get; init; }
    public string? UserAgentInstanceId { get; init; }        // +sip.instance (RFC 5626) for multi-device
}

public sealed record EngineAudioDevice(int Index, string Name, string Driver, int InputChannels, int OutputChannels, bool IsDefaultCapture, bool IsDefaultPlayback);

public enum SipInviteState { Null = 0, Calling = 1, Incoming = 2, Early = 3, Connecting = 4, Confirmed = 5, Disconnected = 6 }

public abstract record SipEngineEvent;

public sealed record RegistrationChangedEvent(int AccountHandle, int StatusCode, string Reason, int ExpiresSeconds, bool IsActive) : SipEngineEvent;

public sealed record IncomingCallEvent(
    int AccountHandle,
    int CallHandle,
    string RemoteUri,
    string? RemoteDisplayName,
    string? SipCallId,
    string? AssertedIdentity,
    string? AlertInfo,
    string? PbxCallId) : SipEngineEvent;

public sealed record CallStateEvent(int CallHandle, SipInviteState State, int LastStatusCode, string? Reason, bool HasEarlyMedia, string? SipCallId, string? RemoteUri) : SipEngineEvent;

public sealed record CallMediaEvent(int CallHandle, bool MediaActive, bool LocalHold, bool RemoteHold) : SipEngineEvent;

public sealed record DtmfReceivedEvent(int CallHandle, char Digit) : SipEngineEvent;

/// <summary>MWI counts; <paramref name="MessageAccount"/> is the NOTIFY's Message-Account as sent (ABI 5), or null.</summary>
public sealed record MwiEvent(int AccountHandle, int NewMessages, int OldMessages, string? MessageAccount = null) : SipEngineEvent;

public sealed record PresenceEvent(int BuddyHandle, BlfState State, string? Note) : SipEngineEvent;

public sealed record TransferStatusEvent(int CallHandle, int StatusCode, bool IsFinal) : SipEngineEvent;

/// <summary>A received REFER asks to call <paramref name="TargetUri"/> instead; null = the request was withdrawn.</summary>
public sealed record TransferRequestEvent(int CallHandle, string? TargetUri) : SipEngineEvent;

public sealed record EngineErrorEvent(string Area, int Status, string Message) : SipEngineEvent;
