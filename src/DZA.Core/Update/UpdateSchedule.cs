namespace DZA.Core.Update;

/// <summary>
/// Pure scheduling policy for update checks: a normal interval, exponential backoff with a cap and jitter on
/// consecutive failures, and strict honouring of GitHub rate-limit resets. An unreachable GitHub therefore costs
/// almost nothing and never affects the desktop environment.
/// </summary>
public static class UpdateSchedule
{
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(6);

    /// <param name="jitter01">A value in [0,1) used to spread load (inject a Random value; fixed in tests).</param>
    public static TimeSpan NextDelay(
        TimeSpan interval, int consecutiveFailures, double jitter01, DateTimeOffset now, DateTimeOffset? rateLimitResetUtc = null)
    {
        TimeSpan delay;
        if (consecutiveFailures <= 0)
        {
            delay = interval;
        }
        else
        {
            var exp = Math.Min(consecutiveFailures, 10);
            var seconds = Math.Min(interval.TotalSeconds * Math.Pow(2, exp), MaxBackoff.TotalSeconds);
            delay = TimeSpan.FromSeconds(seconds);
        }

        // +/-10% jitter so many installs do not call GitHub in lock-step.
        var factor = 0.9 + 0.2 * Math.Clamp(jitter01, 0, 0.999999);
        delay = TimeSpan.FromSeconds(delay.TotalSeconds * factor);

        if (rateLimitResetUtc is { } reset && reset > now)
        {
            var untilReset = reset - now + TimeSpan.FromSeconds(5);
            if (untilReset > delay)
            {
                delay = untilReset;
            }
        }
        return delay < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : delay;
    }
}
