namespace IVRTOP.Dialer.Domain;

public enum CallDirection { Outgoing = 0, Incoming = 1 }

/// <summary>Single source of truth for call state - see Core/Calls/CallStateMachine.</summary>
public enum CallState
{
    Idle = 0,
    /// <summary>Outgoing: INVITE sent, waiting for provisional response.</summary>
    Calling = 1,
    /// <summary>Outgoing: 180 received (remote is ringing).</summary>
    RemoteRinging = 2,
    /// <summary>Outgoing: 183 with SDP - early media is playing.</summary>
    EarlyMedia = 3,
    /// <summary>Incoming: we are ringing the user.</summary>
    IncomingRinging = 4,
    /// <summary>Answer sent / 200 received, waiting for ACK + media.</summary>
    Connecting = 5,
    Active = 6,
    LocalHold = 7,
    RemoteHold = 8,
    Transferring = 9,
    Ending = 10,
    Ended = 11,
}

public enum CallOutcome
{
    Unknown = 0,
    Answered = 1,
    Missed = 2,
    Rejected = 3,
    Cancelled = 4,
    Failed = 5,
    Busy = 6,
    Blocked = 7,
    AnsweredElsewhere = 8,
    Transferred = 9,
    NoAnswer = 10,
}

public sealed class CallRecord
{
    public long Id { get; set; }
    /// <summary>SIP Call-ID - used for de-duplication against PBX CDR.</summary>
    public string? SipCallId { get; set; }
    public string? PbxUniqueId { get; set; }
    public Guid AccountId { get; set; }
    public CallDirection Direction { get; set; }
    public CallOutcome Outcome { get; set; }
    public string RemoteNumber { get; set; } = "";
    public string? RemoteDisplayName { get; set; }
    public long? ContactId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public int SipStatusCode { get; set; }
    public string? EndReason { get; set; }
    public bool Seen { get; set; }
    public string Source { get; set; } = "local"; // local | cdr

    public TimeSpan Duration => AnsweredAt is { } a && EndedAt is { } e ? e - a : TimeSpan.Zero;
}

public sealed record CallQuality(
    string Codec,
    int ClockRate,
    double RttMs,
    double JitterMs,
    double PacketLossPercent,
    double TxBitrateKbps,
    double RxBitrateKbps,
    bool Srtp,
    int MosEstimateX10)
{
    public static CallQuality Empty { get; } = new("", 0, 0, 0, 0, 0, 0, false, 0);

    /// <summary>Simplified E-model (ITU-T G.107) → MOS. Indicative only.</summary>
    public static int EstimateMosX10(double rttMs, double jitterMs, double lossPercent)
    {
        var effLatency = rttMs / 2 + jitterMs * 2 + 10;
        var r = effLatency < 160 ? 93.2 - effLatency / 40 : 93.2 - (effLatency - 120) / 10;
        r -= lossPercent * 2.5;
        r = Math.Clamp(r, 0, 100);
        var mos = 1 + 0.035 * r + 0.000007 * r * (r - 60) * (100 - r);
        return (int)Math.Round(Math.Clamp(mos, 1, 4.5) * 10);
    }
}
