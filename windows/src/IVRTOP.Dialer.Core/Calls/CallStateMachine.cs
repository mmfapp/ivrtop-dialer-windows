using IVRTOP.Dialer.Core.Abstractions;
using IVRTOP.Dialer.Domain;
using Microsoft.Extensions.Logging;

namespace IVRTOP.Dialer.Core.Calls;

/// <summary>
/// The single source of truth for call state. All engine events and user commands are translated
/// into <see cref="CallTrigger"/>s; invalid transitions are rejected (and logged) instead of
/// corrupting state. Thread-safe: transitions happen under a lock, events are raised after release.
/// </summary>
public sealed class CallStateMachine(ILogger<CallStateMachine> logger) : ICallStateMachine
{
    private static readonly Dictionary<(CallState, CallTrigger), CallState> Transitions = BuildTable();

    private readonly Lock _gate = new();
    private readonly List<CallSession> _sessions = [];

    public event EventHandler<CallStateChangedEventArgs>? StateChanged;

    public IReadOnlyList<CallSession> ActiveCalls
    {
        get { lock (_gate) { return _sessions.Where(s => !s.IsTerminal).ToArray(); } }
    }

    public CallSession Create(CallDirection direction, Guid accountId, string remoteUri, string remoteNumber, string? displayName)
    {
        var s = new CallSession
        {
            Direction = direction,
            AccountId = accountId,
            RemoteUri = remoteUri,
            RemoteNumber = remoteNumber,
            RemoteDisplayName = displayName,
        };
        lock (_gate)
        {
            _sessions.Add(s);
            // Prune ended sessions older than a minute to keep the list small during long uptimes.
            _sessions.RemoveAll(x => x.IsTerminal && x.EndedAt < DateTimeOffset.UtcNow.AddMinutes(-1));
        }
        return s;
    }

    public CallSession? Find(Guid sessionId)
    {
        lock (_gate) { return _sessions.FirstOrDefault(s => s.Id == sessionId); }
    }

    public CallSession? FindByEngineHandle(int callHandle)
    {
        lock (_gate) { return _sessions.LastOrDefault(s => s.EngineCallHandle == callHandle && !s.IsTerminal); }
    }

    internal void BindEngineHandle(CallSession s, int handle)
    {
        lock (_gate) { s.EngineCallHandle = handle; }
    }

    public bool TryFire(Guid sessionId, CallTrigger trigger, int sipStatus = 0, string? reason = null)
    {
        CallStateChangedEventArgs? args;
        lock (_gate)
        {
            var s = _sessions.FirstOrDefault(x => x.Id == sessionId);
            if (s is null) return false;

            if (!TryGetNext(s.State, trigger, out var next))
            {
                logger.LogDebug("Ignored call trigger {Trigger} in state {State} (call {Id})", trigger, s.State, s.Id);
                return false;
            }

            var from = s.State;
            s.PreviousState = from;
            s.State = next;
            if (sipStatus != 0) s.LastSipStatus = sipStatus;
            if (reason is not null && next == CallState.Ended) s.EndReason = reason;

            if (next == CallState.Active && s.AnsweredAt is null) s.AnsweredAt = DateTimeOffset.UtcNow;
            if (next == CallState.Ended)
            {
                s.EndedAt = DateTimeOffset.UtcNow;
                s.Outcome = ResolveOutcome(s, sipStatus);
            }

            args = from == next ? null : new CallStateChangedEventArgs(s, from, next, trigger);
        }

        if (args is not null)
        {
            logger.LogInformation("Call {Id}: {From} -> {To} ({Trigger}, {Status})", args.Session.Id, args.From, args.To, trigger, sipStatus);
            StateChanged?.Invoke(this, args);
        }
        return true;
    }

    public static bool TryGetNext(CallState current, CallTrigger trigger, out CallState next)
    {
        // Disconnect is always accepted from any non-terminal state.
        if (trigger == CallTrigger.Disconnected && current != CallState.Ended)
        {
            next = CallState.Ended;
            return true;
        }
        return Transitions.TryGetValue((current, trigger), out next);
    }

    internal static CallOutcome ResolveOutcome(CallSession s, int sipStatus)
    {
        if (s.Outcome is CallOutcome.Blocked or CallOutcome.Transferred) return s.Outcome;
        if (s.AnsweredAt is not null) return CallOutcome.Answered;

        if (s.Direction == CallDirection.Incoming)
        {
            if (s.HangupRequestedLocally) return CallOutcome.Rejected;
            // Asterisk sends CANCEL with Reason: SIP;cause=200;text="Call completed elsewhere" when another device answers.
            if (s.EndReason?.Contains("completed elsewhere", StringComparison.OrdinalIgnoreCase) == true ||
                s.EndReason?.Contains("cause=200", StringComparison.OrdinalIgnoreCase) == true)
                return CallOutcome.AnsweredElsewhere;
            return CallOutcome.Missed;
        }

        if (s.HangupRequestedLocally) return CallOutcome.Cancelled;
        return sipStatus switch
        {
            486 or 600 => CallOutcome.Busy,
            408 or 480 => CallOutcome.NoAnswer,
            603 => CallOutcome.Rejected,
            487 => CallOutcome.Cancelled,
            _ => CallOutcome.Failed,
        };
    }

    private static Dictionary<(CallState, CallTrigger), CallState> BuildTable()
    {
        var t = new Dictionary<(CallState, CallTrigger), CallState>
        {
            // Outgoing
            [(CallState.Idle, CallTrigger.Dial)] = CallState.Calling,
            [(CallState.Calling, CallTrigger.Provisional180)] = CallState.RemoteRinging,
            [(CallState.Calling, CallTrigger.Provisional183)] = CallState.EarlyMedia,
            [(CallState.RemoteRinging, CallTrigger.Provisional183)] = CallState.EarlyMedia,
            [(CallState.EarlyMedia, CallTrigger.Provisional180)] = CallState.EarlyMedia,
            [(CallState.RemoteRinging, CallTrigger.Provisional180)] = CallState.RemoteRinging,
            [(CallState.Calling, CallTrigger.Confirmed)] = CallState.Active,
            [(CallState.RemoteRinging, CallTrigger.Confirmed)] = CallState.Active,
            [(CallState.EarlyMedia, CallTrigger.Confirmed)] = CallState.Active,

            // Incoming
            [(CallState.Idle, CallTrigger.Incoming)] = CallState.IncomingRinging,
            [(CallState.IncomingRinging, CallTrigger.Answer)] = CallState.Connecting,
            [(CallState.Connecting, CallTrigger.Confirmed)] = CallState.Active,
            [(CallState.IncomingRinging, CallTrigger.Confirmed)] = CallState.Active,

            // In-call
            [(CallState.Active, CallTrigger.HoldLocal)] = CallState.LocalHold,
            [(CallState.RemoteHold, CallTrigger.HoldLocal)] = CallState.LocalHold,
            [(CallState.LocalHold, CallTrigger.ResumeLocal)] = CallState.Active,
            [(CallState.Active, CallTrigger.RemoteHoldOn)] = CallState.RemoteHold,
            [(CallState.RemoteHold, CallTrigger.RemoteHoldOff)] = CallState.Active,
            [(CallState.Active, CallTrigger.Confirmed)] = CallState.Active, // re-INVITE confirmations
            [(CallState.LocalHold, CallTrigger.Confirmed)] = CallState.LocalHold,
            [(CallState.RemoteHold, CallTrigger.Confirmed)] = CallState.RemoteHold,
            [(CallState.Active, CallTrigger.TransferStarted)] = CallState.Transferring,
            [(CallState.LocalHold, CallTrigger.TransferStarted)] = CallState.Transferring,
            [(CallState.Transferring, CallTrigger.TransferFailed)] = CallState.LocalHold,
        };

        // Hang-up from any live / pre-answer state
        foreach (var s in new[] { CallState.Calling, CallState.RemoteRinging, CallState.EarlyMedia, CallState.IncomingRinging,
                     CallState.Connecting, CallState.Active, CallState.LocalHold, CallState.RemoteHold, CallState.Transferring })
        {
            t[(s, CallTrigger.Hangup)] = CallState.Ending;
        }
        return t;
    }
}
