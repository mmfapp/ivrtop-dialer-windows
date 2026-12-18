using IVRTOP.Dialer.Core.Policies;
using Xunit;

namespace IVRTOP.Dialer.Tests;

public class AppLockPolicyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Locked_at_start_only_when_on()
    {
        var p = new AppLockPolicy();
        p.Start(true);
        Assert.True(p.IsLocked);
        p.Start(false);
        Assert.False(p.IsLocked);
    }

    [Fact]
    public void Locks_again_after_five_minutes_away()
    {
        var p = new AppLockPolicy();
        p.Start(true);
        p.Unlock();
        p.Deactivated(T0);
        Assert.False(p.Activated(true, T0.AddMinutes(4).AddSeconds(59)));   // back in time
        p.Deactivated(T0.AddMinutes(10));
        Assert.True(p.Activated(true, T0.AddMinutes(15)));                  // exactly 5 minutes
    }

    [Fact]
    public void Switching_between_its_own_windows_keeps_the_first_moment()
    {
        var p = new AppLockPolicy();
        p.Start(true);
        p.Unlock();
        p.Deactivated(T0);                       // main window loses focus
        p.Deactivated(T0.AddMinutes(4));         // a second deactivation does not restart the clock
        Assert.True(p.Activated(true, T0.AddMinutes(5)));
    }

    [Fact]
    public void Never_locks_when_off_and_stays_locked_until_unlocked()
    {
        var p = new AppLockPolicy();
        p.Start(false);
        p.Deactivated(T0);
        Assert.False(p.Activated(false, T0.AddHours(3)));

        p.Start(true);
        Assert.True(p.Activated(true, T0));      // no absence, still locked from start
        p.Unlock();
        Assert.False(p.Activated(true, T0.AddSeconds(1)));
    }

    [Fact]
    public void Activation_without_a_recorded_absence_does_not_lock()
    {
        var p = new AppLockPolicy();
        p.Start(true);
        p.Unlock();
        Assert.False(p.Activated(true, T0.AddDays(1)));
    }
}
