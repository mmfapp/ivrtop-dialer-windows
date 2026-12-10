using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Core.Calls;

/// <summary>
/// One call leg. Mutated ONLY by <see cref="CallStateMachine"/> (state) and CallManager (metadata)
/// under the state machine lock; consumers get change notifications and must treat it as read-only.
/// </summary>
public sealed class CallSession
{
    public Guid Id { get; } = Guid.NewGuid();
    public int EngineCallHandle { get; internal set; } = -1;
    public Guid AccountId { get; internal set; }
    public CallDirection Direction { get; internal set; }
    public CallState State { get; internal set; } = CallState.Idle;
    public CallState PreviousState { get; internal set; } = CallState.Idle;
    public string RemoteUri { get; internal set; } = "";
    public string RemoteNumber { get; internal set; } = "";
    public string? RemoteDisplayName { get; internal set; }
    public string? SipCallId { get; internal set; }
    public string? PbxCallId { get; internal set; }
    public long? ContactId { get; internal set; }
    public string? ContactPhotoPath { get; internal set; }
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? AnsweredAt { get; internal set; }
    public DateTimeOffset? EndedAt { get; internal set; }
    public int LastSipStatus { get; internal set; }
    public string? EndReason { get; internal set; }
    public CallOutcome Outcome { get; internal set; }
    public bool IsMuted { get; internal set; }
    public bool IsRecording { get; internal set; }
    /// <summary>A received REFER (the PBX or the other side) asks to call this URI instead; null = none. Nothing is
    /// dialed until the user chooses (<c>ICallManager.AnswerTransferRequestAsync</c>).</summary>
    public string? TransferRequestTarget { get; internal set; }
    public bool RingerSilenced { get; internal set; }
    public bool HangupRequestedLocally { get; internal set; }
    public bool IsSilentByPolicy { get; internal set; }
    public Guid? ConsultationOf { get; internal set; }
    public Guid? ConferenceGroup { get; internal set; }
    public long HistoryRecordId { get; internal set; }

    public bool IsTerminal => State is CallState.Ended;
    public bool IsLive => State is CallState.Active or CallState.LocalHold or CallState.RemoteHold or CallState.Transferring;
    public bool IsRingingIncoming => State == CallState.IncomingRinging;
    public TimeSpan Elapsed => AnsweredAt is { } a ? (EndedAt ?? DateTimeOffset.UtcNow) - a : TimeSpan.Zero;

    public string Title => !string.IsNullOrWhiteSpace(RemoteDisplayName) ? RemoteDisplayName! : RemoteNumber;
}

public enum CallTrigger
{
    Dial,
    Provisional180,
    Provisional183,
    Incoming,
    Answer,
    Confirmed,
    HoldLocal,
    ResumeLocal,
    RemoteHoldOn,
    RemoteHoldOff,
    TransferStarted,
    TransferFailed,
    Hangup,
    Disconnected,
}

public sealed class CallStateChangedEventArgs(CallSession session, CallState from, CallState to, CallTrigger trigger) : EventArgs
{
    public CallSession Session { get; } = session;
    public CallState From { get; } = from;
    public CallState To { get; } = to;
    public CallTrigger Trigger { get; } = trigger;
}
