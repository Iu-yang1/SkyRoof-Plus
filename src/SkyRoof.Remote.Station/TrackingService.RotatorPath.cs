using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class TrackingService
{
    internal RotatorPoint BuildTrackingPoint(TrackingRequest request, TrackingSnapshot current,
        IReadOnlyList<PassSkyPoint>? plannedSky, CancellationToken token)
    {
        var point = new RotatorPoint { AzimuthDegrees = current.AzimuthDegrees, ElevationDegrees = current.ElevationDegrees };
        if (!string.Equals(Environment.GetEnvironmentVariable("SKYROOF_ROTATOR_OPTIMIZE_PATH"), "true",
            StringComparison.OrdinalIgnoreCase)) return point;
        point.OptimizeTracking = true;
        long now = current.UtcUnixMilliseconds;
        // Reuse the scheduled pass's predicted sky path instead of sampling
        // the orbit again. For manual tracking use a bounded 90 s horizon.
        if (plannedSky is { Count: > 0 })
        {
            point.FutureSky.AddRange(plannedSky.Where(p => p.UtcMilliseconds > now &&
                p.UtcMilliseconds <= now + 90000).OrderBy(p => p.UtcMilliseconds));
        }
        else
        {
            for (int i = 1; i <= 6; i++)
            {
                token.ThrowIfCancellationRequested();
                var future = request.Clone();
                future.UtcUnixMilliseconds = now + i * 15000L;
                var prediction = Calculate(future);
                if (prediction.ElevationDegrees < request.ElevationMaskDegrees) break;
                point.FutureSky.Add(new PassSkyPoint { UtcMilliseconds = future.UtcUnixMilliseconds,
                    AzimuthDegrees = prediction.AzimuthDegrees, ElevationDegrees = prediction.ElevationDegrees });
            }
        }
        return point;
    }
}
