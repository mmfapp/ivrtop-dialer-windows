namespace IVRTOP.Dialer.Core.Policies;

/// <summary>
/// When the app lock (Windows Hello) covers the main and compact windows: from start, and again when the app comes
/// back after <see cref="LockAfter"/> or more without any of its windows in the foreground (hidden in the tray,
/// minimised, or another app in front). Incoming calls are not affected: the popup and the notification still answer.
/// Pure state; the caller passes the time.
/// </summary>
public sealed class AppLockPolicy
{
    public static readonly TimeSpan LockAfter = TimeSpan.FromMinutes(5);

    private DateTimeOffset? _awaySince;

    public bool IsLocked { get; private set; }

    /// <summary>App start: locked when the lock is on.</summary>
    public void Start(bool enabled)
    {
        IsLocked = enabled;
        _awaySince = null;
    }

    /// <summary>One of the app's windows lost the foreground. Switching between its own windows comes back within
    /// moments, so only the first deactivation of an absence counts.</summary>
    public void Deactivated(DateTimeOffset now) => _awaySince ??= now;

    /// <summary>One of the app's windows came to the foreground. Returns whether it is locked now.</summary>
    public bool Activated(bool enabled, DateTimeOffset now)
    {
        if (enabled && _awaySince is { } since && now - since >= LockAfter) IsLocked = true;
        _awaySince = null;
        return IsLocked;
    }

    /// <summary>Windows Hello confirmed the user (or the lock was switched off).</summary>
    public void Unlock() => IsLocked = false;
}
