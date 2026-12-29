namespace Mania;

// Space request starts without holding the lock during the response body. All
// workers targeting an endpoint observe the longest outstanding Retry-After.
internal sealed class DownloadThrottle(TimeSpan interval)
{
    readonly Lock sync = new();
    DateTimeOffset next, retryAt;
    public DateTimeOffset RetryAt { get { lock (sync) return retryAt; } }

    public void Defer(TimeSpan duration)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(duration.TotalSeconds, 2, 86400));
        lock (sync)
            if (until > retryAt) retryAt = until;
    }

    public async Task<bool> TryStart(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan wait;
            lock (sync)
            {
                var now = DateTimeOffset.UtcNow;
                if (retryAt > now) return false;
                wait = next - now;
                if (wait <= TimeSpan.Zero)
                {
                    next = now + interval;
                    return true;
                }
            }
            // Task.Delay rounds sub-millisecond waits down to zero.
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds)), ct);
        }
    }
}
