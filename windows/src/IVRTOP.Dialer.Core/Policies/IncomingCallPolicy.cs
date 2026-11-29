using IVRTOP.Dialer.Core.Phone;
using IVRTOP.Dialer.Domain;

namespace IVRTOP.Dialer.Core.Policies;

public enum IncomingDecisionKind { Ring, RingSilently, Reject, RedirectVoicemail, Forward, Block }

public sealed record IncomingDecision(IncomingDecisionKind Kind, string? Target = null, string? Reason = null);

public sealed record IncomingContext(
    SipAccount Account,
    string CallerNumber,
    bool CallerIsAnonymous,
    bool CallerIsFavorite,
    int ActiveCallCount,
    bool CallWaitingEnabled,
    DateTimeOffset Now,
    TimeZoneInfo TimeZone,
    IReadOnlyList<DateTimeOffset> RecentCallsFromSameNumber);

/// <summary>
/// Pure decision logic for incoming calls: block list → account availability → DND → call waiting.
/// Kept free of I/O so it is fully unit-testable.
/// </summary>
public static class IncomingCallPolicy
{
    public static IncomingDecision Decide(IncomingContext ctx, AppSettings settings, IReadOnlyList<BlockRule> rules)
    {
        if (!ctx.Account.AcceptIncoming)
            return new(IncomingDecisionKind.Reject, Reason: "account-incoming-disabled");

        if (BlockListEvaluator.IsBlocked(ctx.CallerNumber, ctx.CallerIsAnonymous, settings.BlockMode, settings.BlockAnonymous, rules, settings.DefaultCountryCode))
            return new(IncomingDecisionKind.Block, Reason: "blocked");

        if (DndEvaluator.IsActive(settings.Dnd, ctx.Account, ctx.Now, ctx.TimeZone))
        {
            var breakThrough = (settings.Dnd.AllowFavorites && ctx.CallerIsFavorite)
                || (settings.Dnd.RepeatCallerMinutes > 0 && ctx.RecentCallsFromSameNumber.Any(t => ctx.Now - t <= TimeSpan.FromMinutes(settings.Dnd.RepeatCallerMinutes)));
            if (!breakThrough)
            {
                return settings.Dnd.Action switch
                {
                    DndAction.Reject => new(IncomingDecisionKind.Reject, Reason: "dnd"),
                    DndAction.Voicemail when !string.IsNullOrWhiteSpace(ctx.Account.VoicemailNumber)
                        => new(IncomingDecisionKind.RedirectVoicemail, ctx.Account.VoicemailNumber, "dnd"),
                    DndAction.Forward when !string.IsNullOrWhiteSpace(settings.Dnd.ForwardTo)
                        => new(IncomingDecisionKind.Forward, settings.Dnd.ForwardTo, "dnd"),
                    _ => new(IncomingDecisionKind.RingSilently, Reason: "dnd"),
                };
            }
        }

        if (ctx.ActiveCallCount > 0 && !settings.CallWaitingEnabled)
            return new(IncomingDecisionKind.Reject, Reason: "busy");

        return new(IncomingDecisionKind.Ring);
    }
}

public static class DndEvaluator
{
    public static bool IsActive(DndSettings dnd, SipAccount? account, DateTimeOffset now, TimeZoneInfo tz)
    {
        if (account?.Dnd == true) return true;
        if (dnd.ManualOn && (dnd.Until is null || dnd.Until > now)) return true;
        if (dnd.Schedule.Enabled && IsInSchedule(dnd.Schedule, TimeZoneInfo.ConvertTime(now, tz))) return true;
        return false;
    }

    public static bool IsInSchedule(DndSchedule schedule, DateTimeOffset localNow)
    {
        var t = TimeOnly.FromDateTime(localNow.DateTime);
        var day = localNow.DayOfWeek;
        var prevDay = (DayOfWeek)(((int)day + 6) % 7);
        foreach (var w in schedule.Windows)
        {
            if (w.From <= w.To)
            {
                if (w.Day == day && t >= w.From && t < w.To) return true;
            }
            else
            {
                // Overnight window, e.g. Fri 22:00 → 07:00
                if (w.Day == day && t >= w.From) return true;
                if (w.Day == prevDay && t < w.To) return true;
            }
        }
        return false;
    }
}

public static class BlockListEvaluator
{
    public static bool IsBlocked(string callerNumber, bool anonymous, BlockListMode mode, bool blockAnonymous, IReadOnlyList<BlockRule> rules, string defaultCountryCode = "972")
    {
        if (anonymous)
            return blockAnonymous || rules.Any(r => r.Kind == BlockRuleKind.Anonymous && !r.IsAllow) || mode == BlockListMode.AllowListOnly;

        var key = PhoneNumberNormalizer.ToMatchKey(callerNumber, defaultCountryCode);
        if (key.Length == 0) return false;

        bool Match(BlockRule r) => r.Kind switch
        {
            BlockRuleKind.ExactNumber => key == PhoneNumberNormalizer.ToMatchKey(r.Pattern, defaultCountryCode),
            BlockRuleKind.Prefix => key.StartsWith(PhoneNumberNormalizer.ToMatchKey(r.Pattern, defaultCountryCode), StringComparison.Ordinal),
            _ => false,
        };

        if (rules.Any(r => r.IsAllow && Match(r))) return false;
        if (mode == BlockListMode.AllowListOnly) return true;
        return rules.Any(r => !r.IsAllow && Match(r));
    }

    public static bool IsAnonymousCaller(string? uriUser, string? displayName)
    {
        var u = (uriUser ?? "").Trim().ToLowerInvariant();
        var d = (displayName ?? "").Trim().ToLowerInvariant();
        return u is "" or "anonymous" or "restricted" or "unknown" or "unavailable" or "private"
            || d is "anonymous" or "restricted" or "private";
    }
}
