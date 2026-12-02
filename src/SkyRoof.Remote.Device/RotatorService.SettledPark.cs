using System.Diagnostics;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

public sealed partial class RotatorService
{
    // Same arrival/settling/post-STOP decision engine as native RC-3040S.
    // rotctld acknowledgement and reported angles do not prove shaft home.
    private async Task<RotatorPosition> ParkSettledAsync(RotatorParkRequest request, long revision,
        int timeoutSeconds, CancellationToken token)
    {
        var sequence = new global::SkyRoof.RotatorParkSequence(request.Waypoints.Select(p =>
            (p.AzimuthDegrees, p.ElevationDegrees)), DateTime.UtcNow, verifyStopReadback: true);
        var elapsed = Stopwatch.StartNew();
        DateTime commandUtc = default, stopUtc = default;
        var latest = await ExecuteAsync(FormatPoint(request.Waypoints[0]), token, revision, utc => commandUtc = utc);
        while (true)
        {
            if (revision != Volatile.Read(ref _motionRevision))
                throw new RpcException(new Status(StatusCode.Aborted, "Settled PARK superseded."));
            if (elapsed.Elapsed > TimeSpan.FromSeconds(timeoutSeconds))
                throw new RpcException(new Status(StatusCode.DeadlineExceeded, "Settled PARK waypoint timeout."));
            var utc = DateTime.UtcNow;
            var progress = sequence.Observe(utc, utc, latest.AzimuthDegrees, latest.ElevationDegrees,
                latest.HasPosition && latest.ReadbackFresh, commandUtc, stopUtc);
            switch (progress)
            {
                case global::SkyRoof.ParkSequenceProgress.Completed:
                    latest.StopTransmitted = true;
                    return latest;
                case global::SkyRoof.ParkSequenceProgress.Aborted:
                    throw new RpcException(new Status(StatusCode.FailedPrecondition, sequence.AbortReason));
                case global::SkyRoof.ParkSequenceProgress.NextWaypoint:
                    elapsed.Restart();
                    latest = await ExecuteAsync(FormatPoint(request.Waypoints[sequence.Index]), token, revision,
                        stamp => commandUtc = stamp);
                    continue;
                case global::SkyRoof.ParkSequenceProgress.StopRequested:
                    await SendParkFinalStopAsync(revision, token);
                    stopUtc = DateTime.UtcNow;
                    break;
            }
            await Task.Delay(500, token);
            latest = await ExecuteAsync(null, token, revision);
        }
    }

    private async Task SendParkFinalStopAsync(long revision, CancellationToken token)
    {
        // Keep the final PARK STOP ordered before any later Point command.
        await _gate.WaitAsync(token);
        try
        {
            if (revision != Volatile.Read(ref _motionRevision))
                throw new RpcException(new Status(StatusCode.Aborted, "Settled PARK superseded."));
            await SendStopAsync(token);
        }
        finally { _gate.Release(); }
    }
}
