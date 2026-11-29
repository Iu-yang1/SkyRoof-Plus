using System.Diagnostics;

namespace SkyRoof.Remote.Foundation.Timing;

public static class StationMonotonicClock
{
    public static long Now => Stopwatch.GetElapsedTime(0).Ticks * 100;
    public static long UtcNow => (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100;
    public static StationClockAnchor Capture()
    {
        long before = Now;
        long utc = UtcNow;
        return new(utc, before + (Now - before) / 2);
    }

    public static async Task WaitUntilAsync(long target, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            long remaining = target - Now;
            if (remaining <= 0) return;
            // Avoid an entire Windows timer quantum in the final packet interval.
            if (remaining <= 2_000_000)
            {
                Thread.SpinWait(64);
                continue;
            }
            if (remaining <= 15_000_000)
            {
                Thread.Yield();
                continue;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(remaining / 1e6 - 15, 1, 1000)), ct);
        }
    }
}
