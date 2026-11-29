namespace IVRTOP.Dialer.Domain;

public enum DndAction
{
    /// <summary>Accept the call silently (no ring, no popup), log as missed.</summary>
    SilenceRinger = 0,
    /// <summary>Reply 486 Busy Here / 603 Decline.</summary>
    Reject = 1,
    /// <summary>Redirect to the account voicemail (302 to voicemail number or feature code).</summary>
    Voicemail = 2,
    /// <summary>Redirect (302) to a fixed destination. Only when the PBX supports it.</summary>
    Forward = 3,
}

public enum DndScope { Local = 0, Pbx = 1 }

public sealed class DndSchedule
{
    /// <summary>Weekly windows in local time during which DND is ON.</summary>
    public List<DndWindow> Windows { get; set; } = [];
    public bool Enabled { get; set; }
}

public sealed record DndWindow(DayOfWeek Day, TimeOnly From, TimeOnly To);

public sealed class DndSettings
{
    /// <summary>Global manual DND switch (all accounts).</summary>
    public bool ManualOn { get; set; }
    /// <summary>When set, manual DND auto-expires at this moment (UTC).</summary>
    public DateTimeOffset? Until { get; set; }
    public DndAction Action { get; set; } = DndAction.SilenceRinger;
    public string? ForwardTo { get; set; }
    public bool AllowFavorites { get; set; } = true;
    /// <summary>Same number calling twice within this window breaks through (0 = off).</summary>
    public int RepeatCallerMinutes { get; set; }
    public DndSchedule Schedule { get; set; } = new();
    public DndScope Scope { get; set; } = DndScope.Local;
    public bool RespectWindowsFocusAssist { get; set; } = true;
}

public enum BlockRuleKind { ExactNumber = 0, Prefix = 1, Anonymous = 2 }

public enum BlockListMode { BlockList = 0, AllowListOnly = 1 }

public sealed class BlockRule
{
    public long Id { get; set; }
    public BlockRuleKind Kind { get; set; }
    /// <summary>Normalized digits (for ExactNumber / Prefix). Empty for Anonymous.</summary>
    public string Pattern { get; set; } = "";
    public string? Note { get; set; }
    /// <summary>true = allow-list entry (used when mode = AllowListOnly).</summary>
    public bool IsAllow { get; set; }
    /// <summary>local | server</summary>
    public string Scope { get; set; } = "local";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
