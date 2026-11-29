namespace IVRTOP.Dialer.Core.Events;

/// <summary>Event names exposed to integrations (Local API, CRM webhooks). Stable public contract.</summary>
public static class AppEventNames
{
    public const string CallIncoming = "call.incoming";
    public const string CallRinging = "call.ringing";
    public const string CallAnswered = "call.answered";
    public const string CallEnded = "call.ended";
    public const string CallMissed = "call.missed";
    public const string CallFailed = "call.failed";
    public const string AccountRegistered = "account.registered";
    public const string AccountDisconnected = "account.disconnected";
    public const string DndChanged = "dnd.changed";
}

/// <summary>
/// Integration-facing event. Payload must never contain secrets (passwords, tokens, SRTP keys).
/// </summary>
public sealed record AppEvent(string Name, DateTimeOffset At, IReadOnlyDictionary<string, string?> Data);

public interface IAppEventHub
{
    event EventHandler<AppEvent>? Published;
    void Publish(string name, IReadOnlyDictionary<string, string?> data);
}

public sealed class AppEventHub : IAppEventHub
{
    public event EventHandler<AppEvent>? Published;

    public void Publish(string name, IReadOnlyDictionary<string, string?> data)
    {
        var e = new AppEvent(name, DateTimeOffset.UtcNow, data);
        var handlers = Published;
        if (handlers is null) return;
        // Isolate subscribers: one faulty integration must not break call handling.
        foreach (EventHandler<AppEvent> h in handlers.GetInvocationList())
        {
            try { h(this, e); } catch { /* subscriber logs its own errors */ }
        }
    }
}
