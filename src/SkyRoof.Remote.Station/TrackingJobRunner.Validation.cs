using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class TrackingJobRunner
{
    private void Validate(TrackingJobStart request)
    {
        if (request.Tracking is null || request.IntervalMilliseconds < 100)
            throw new RpcException(new Status(StatusCode.InvalidArgument,
                "Tracking configuration and an interval of at least 100 ms are required."));
        var current = request.Tracking.Clone();
        current.UtcUnixMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        try { tracking.Calculate(current); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        { throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message)); }
    }
}
