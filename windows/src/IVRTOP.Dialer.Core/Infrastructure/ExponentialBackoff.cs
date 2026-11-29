namespace IVRTOP.Dialer.Core.Infrastructure;

/// <summary>
/// Exponential backoff with full jitter. Used for re-registration after transport failures.
/// Authentication failures are NOT retried with backoff - they stop after <see cref="MaxAuthFailures"/>
/// so an account never triggers Fail2Ban on the PBX.
/// </summary>
public sealed class ExponentialBackoff(TimeSpan initial, TimeSpan max, Random? random = null)
{
    public const int MaxAuthFailures = 2;
    private readonly Random _random = random ?? Random.Shared;
    public int Attempt { get; private set; }

    public TimeSpan Next()
    {
        var expMs = initial.TotalMilliseconds * Math.Pow(2, Math.Min(Attempt, 16));
        var capped = Math.Min(expMs, max.TotalMilliseconds);
        Attempt++;
        // "Equal jitter": half fixed, half random - keeps a sane minimum delay.
        return TimeSpan.FromMilliseconds(capped / 2 + _random.NextDouble() * capped / 2);
    }

    public void Reset() => Attempt = 0;
}
