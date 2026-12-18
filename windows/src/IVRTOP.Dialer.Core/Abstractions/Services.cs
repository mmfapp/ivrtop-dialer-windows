using IVRTOP.Dialer.Core.Calls;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Core.Abstractions;

public sealed record AccountStatus(Guid AccountId, RegistrationState State, int LastStatusCode, string? Message, DateTimeOffset ChangedAt, int UnreadVoicemails);

public interface ISipAccountManager
{
    IReadOnlyList<SipAccount> Accounts { get; }
    SipAccount? DefaultAccount { get; }
    event EventHandler? AccountsChanged;

    Task LoadAsync(CancellationToken ct = default);
    Task<SipAccount> AddAsync(SipAccount account, string password, string? turnPassword = null);
    Task UpdateAsync(SipAccount account, string? newPassword = null, string? newTurnPassword = null);
    Task RemoveAsync(Guid accountId);
    Task SetEnabledAsync(Guid accountId, bool enabled);
    Task SetDefaultAsync(Guid accountId);
    /// <summary>Saves a voicemail number learned from the PBX when the account has none. Not a connection change:
    /// <c>UpdatedAt</c> stays, so it never causes a new REGISTER. False when the account already has a number.</summary>
    Task<bool> FillVoicemailNumberAsync(Guid accountId, string number);
    /// <summary>Saves the outgoing caller ID picked in the dialer (null = the PBX's own). Not a connection change either:
    /// no new REGISTER.</summary>
    Task SetOutgoingCallerIdAsync(Guid accountId, string? number);
    SipAccount? Find(Guid accountId);
}

public interface IRegistrationManager
{
    event EventHandler<AccountStatus>? StatusChanged;
    AccountStatus GetStatus(Guid accountId);
    IReadOnlyList<AccountStatus> GetAll();
    Task StartAsync(CancellationToken ct = default);
    Task ReconnectAsync(Guid? accountId = null);
    Task OnNetworkChangedAsync();
    Task OnResumeFromSleepAsync();
    Task StopAsync();
    /// <summary>Resolve engine account handle (internal use by CallManager).</summary>
    bool TryGetEngineHandle(Guid accountId, out int handle);
    bool TryGetAccountId(int engineHandle, out Guid accountId);
}

public interface ICallStateMachine
{
    event EventHandler<CallStateChangedEventArgs>? StateChanged;
    IReadOnlyList<CallSession> ActiveCalls { get; }
    CallSession Create(CallDirection direction, Guid accountId, string remoteUri, string remoteNumber, string? displayName);
    bool TryFire(Guid sessionId, CallTrigger trigger, int sipStatus = 0, string? reason = null);
    CallSession? Find(Guid sessionId);
    CallSession? FindByEngineHandle(int callHandle);
}

public interface ICallManager
{
    IReadOnlyList<CallSession> Calls { get; }
    CallSession? FocusedCall { get; }
    event EventHandler<CallSession>? CallAdded;
    event EventHandler<CallSession>? CallUpdated;
    event EventHandler<CallSession>? CallRemoved;
    event EventHandler<CallSession>? IncomingCall;

    Task<CallSession> DialAsync(string destination, Guid? accountId = null, string? displayName = null);
    Task AnswerAsync(Guid sessionId);
    Task RejectAsync(Guid sessionId, bool toVoicemail = false);
    Task SilenceRingerAsync(Guid sessionId);
    Task HangupAsync(Guid sessionId);
    Task HangupAllAsync();
    Task SetHoldAsync(Guid sessionId, bool hold);
    Task SetMuteAsync(Guid sessionId, bool mute);
    Task SendDtmfAsync(Guid sessionId, string digits);
    Task BlindTransferAsync(Guid sessionId, string destination);
    Task<CallSession> StartConsultationAsync(Guid sessionId, string destination);
    Task CompleteAttendedTransferAsync(Guid originalSessionId, Guid consultSessionId);
    /// <summary>The user's answer to a received transfer request (<see cref="CallSession.TransferRequestTarget"/>):
    /// accept = this call waits on hold and the target is called (a new outgoing call), else the call goes on.</summary>
    Task AnswerTransferRequestAsync(Guid sessionId, bool accept);
    Task MergeAsync(IReadOnlyList<Guid> sessionIds);
    Task SwapToAsync(Guid sessionId);
    Task StartLocalRecordingAsync(Guid sessionId, string folder);
    Task StopLocalRecordingAsync(Guid sessionId);
    CallQuality GetQuality(Guid sessionId);
}

public interface IAudioDeviceManager
{
    event EventHandler? DevicesChanged;
    event EventHandler<string>? DeviceLost;
    IReadOnlyList<EngineAudioDevice> CaptureDevices { get; }
    IReadOnlyList<EngineAudioDevice> PlaybackDevices { get; }
    IReadOnlyList<RingerDevice> RingerDevices { get; }
    Task InitializeAsync();
    Task ApplySettingsAsync(AudioSettings settings);
    Task SelectCallDevicesAsync(string? captureName, string? playbackName);
    Task StartRingingAsync(string? ringtoneId);
    Task StopRingingAsync();
    Task PlayTestToneAsync(bool onRinger);
    double GetMicrophoneLevel();
    Task PlayKeypadToneAsync(char key);
}

public sealed record RingerDevice(string Id, string Name, bool IsDefault);

public interface IContactsRepository
{
    Task<IReadOnlyList<Contact>> GetAllAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Contact>> SearchAsync(string query, int limit = 50, CancellationToken ct = default);
    Task<IReadOnlyList<Contact>> SearchT9Async(string digits, int limit = 20, CancellationToken ct = default);
    Task<Contact?> GetAsync(long id, CancellationToken ct = default);
    Task<Contact?> FindByNumberAsync(string number, CancellationToken ct = default);
    Task<IReadOnlyList<Contact>> GetFavoritesAsync(CancellationToken ct = default);
    Task<long> SaveAsync(Contact contact, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public sealed record CallHistoryFilter(CallDirection? Direction = null, CallOutcome? Outcome = null, Guid? AccountId = null, string? Search = null, DateTimeOffset? From = null, DateTimeOffset? To = null, int Limit = 200, int Offset = 0);

public interface ICallHistoryRepository
{
    event EventHandler? Changed;
    Task<long> AddAsync(CallRecord record, CancellationToken ct = default);
    Task UpdateAsync(CallRecord record, CancellationToken ct = default);
    Task<IReadOnlyList<CallRecord>> QueryAsync(CallHistoryFilter filter, CancellationToken ct = default);
    Task<CallRecord?> GetLastOutgoingAsync(CancellationToken ct = default);
    Task<int> CountUnseenMissedAsync(CancellationToken ct = default);
    Task MarkMissedSeenAsync(CancellationToken ct = default);
    Task DeleteAsync(IEnumerable<long> ids, CancellationToken ct = default);
    Task ClearAsync(CancellationToken ct = default);
    /// <summary>Insert or merge a PBX CDR row; de-duplicated by SIP Call-ID / PBX unique id.</summary>
    Task<bool> UpsertFromCdrAsync(CallRecord record, CancellationToken ct = default);
}

public interface IBlockListRepository
{
    Task<IReadOnlyList<BlockRule>> GetAllAsync(CancellationToken ct = default);
    Task<long> AddAsync(BlockRule rule, CancellationToken ct = default);
    Task RemoveAsync(long id, CancellationToken ct = default);
    Task LogBlockedAsync(string number, Guid accountId, CancellationToken ct = default);
}

public interface ISettingsStore
{
    AppSettings Current { get; }
    event EventHandler<AppSettings>? Changed;
    Task LoadAsync();
    Task SaveAsync(Action<AppSettings>? mutate = null);
}

public interface ISecureCredentialStore
{
    Task SetAsync(string key, string secret);
    Task<string?> GetAsync(string key);
    Task DeleteAsync(string key);
    Task DeleteAllAsync();
}

public enum NotificationKind { IncomingCall, MissedCall, Voicemail, AccountDisconnected, AccountReconnected, ConnectionError, UpdateAvailable, RemoteConfigChanged, ServiceMessage }

public sealed record AppNotificationRequest(NotificationKind Kind, string Title, string Body, string? Tag = null, IReadOnlyDictionary<string, string>? Arguments = null, string? ImagePath = null);

public interface INotificationService
{
    event EventHandler<IReadOnlyDictionary<string, string>>? Activated;
    void Initialize();
    void Show(AppNotificationRequest request);
    void Remove(string tag);
    bool IsSystemDoNotDisturbActive();
    void Unregister();
}

public interface ISystemTrayService : IDisposable
{
    event EventHandler<string>? CommandInvoked;
    void Show();
    void SetState(TrayState state, string tooltip);
    void ShowBalloon(string title, string text);
    /// <summary>(Re)registers the enabled global hotkeys and returns the actions whose combination another
    /// application already holds (those are skipped).</summary>
    IReadOnlyList<string> RegisterHotkeys(IEnumerable<HotkeyBinding> bindings);
    /// <summary>Releases every global hotkey, so the settings editor can record a combination the app itself holds.
    /// <see cref="RegisterHotkeys"/> brings them back.</summary>
    void SuspendHotkeys();
}

public enum TrayState { Connected, Connecting, Disconnected, Incoming, Active, Dnd, Missed }

public interface ILocalIntegrationService : IAsyncDisposable
{
    bool IsRunning { get; }
    Task StartAsync(CancellationToken ct = default);
    Task StopAsync();
}

public sealed record UpdateInfo(string Version, string? ReleaseNotesMarkdown, bool IsMandatory, long SizeBytes);

public interface IUpdateService
{
    bool IsSupported { get; }
    string CurrentVersion { get; }
    Task<UpdateInfo?> CheckAsync(CancellationToken ct = default);
    Task DownloadAsync(IProgress<int>? progress = null, CancellationToken ct = default);
    /// <summary>Applies and restarts. Refuses while a call is active.</summary>
    Task<bool> ApplyAndRestartAsync();
}

/// <summary>Optional PBX-specific capabilities (IVRTOP backend / Asterisk ARI). Generic SIP providers use the null provider.</summary>
public interface IPbxIntegrationProvider
{
    string Name { get; }
    bool IsAvailableFor(SipAccount account);
    Task<IReadOnlyList<VoicemailMessage>> GetVoicemailsAsync(SipAccount account, CancellationToken ct = default);
    Task<Stream> OpenVoicemailAudioAsync(SipAccount account, string messageId, CancellationToken ct = default);
    Task DeleteVoicemailAsync(SipAccount account, string messageId, CancellationToken ct = default);
    Task MarkVoicemailHeardAsync(SipAccount account, string messageId, CancellationToken ct = default);
    Task<IReadOnlyList<CallRecord>> GetCdrAsync(SipAccount account, DateTimeOffset since, CancellationToken ct = default);
    Task<IReadOnlyList<ExtensionEntry>> GetExtensionsAsync(SipAccount account, CancellationToken ct = default);
    Task SetServerDndAsync(SipAccount account, bool enabled, CancellationToken ct = default);
    Task<IReadOnlyList<BlockRule>> GetServerBlocklistAsync(SipAccount account, CancellationToken ct = default);
}

public interface IUiDispatcher
{
    bool HasThreadAccess { get; }
    void Post(Action action);
    Task InvokeAsync(Func<Task> action);
}

public interface ILocalizer
{
    string this[string key] { get; }
    string Format(string key, params object[] args);
    bool IsRightToLeft { get; }
    string Language { get; }
}

/// <summary>Stable per-installation identity (used for +sip.instance and IVRTOP device registration).</summary>
public interface IDeviceIdentity
{
    /// <summary>Random UUID generated on first run; not derived from hardware identifiers.</summary>
    string InstanceId { get; }
    string DeviceName { get; }
    string AppVersion { get; }
    string Platform { get; }
}
