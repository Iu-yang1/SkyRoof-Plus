using System.Drawing;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

public sealed partial class RotatorService
{
    private async Task<RotatorPosition> PointOptimizedAsync(RotatorPoint request, CancellationToken token)
    {
        static global::SkyRoof.Bearing Bearing(double az, double el)
        {
            if (!double.IsFinite(az) || !double.IsFinite(el) || el is < -90 or > 90)
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid sky bearing."));
            return new global::SkyRoof.Bearing(az * Math.PI / 180, el * Math.PI / 180);
        }

        var sky = new List<global::SkyRoof.Bearing> { Bearing(request.AzimuthDegrees, request.ElevationDegrees) };
        foreach (var sample in request.FutureSky)
            sky.Add(Bearing(sample.AzimuthDegrees, sample.ElevationDegrees));

        long revision = Interlocked.Increment(ref _motionRevision);
        var actual = await ExecuteAsync(null, token, revision);
        var current = new global::SkyRoof.Bearing(actual.AzimuthDegrees * Math.PI / 180, actual.ElevationDegrees * Math.PI / 180);
        var bounds = RectangleF.FromLTRB((float)(_minAz * Math.PI / 180), (float)(_minEl * Math.PI / 180),
            (float)(_maxAz * Math.PI / 180), (float)(_maxEl * Math.PI / 180));
        var path = new global::SkyRoof.PathOptimizer(bounds, 5).OptimizePath(sky, current);
        var first = path[0];
        var point = new RotatorPoint
        {
            AzimuthDegrees = Math.Clamp(first.AzDeg, _minAz, _maxAz),
            ElevationDegrees = Math.Clamp(first.ElDeg, _minEl, _maxEl)
        };
        ValidatePoint(point);
        return await ExecuteAsync(FormatPoint(point), token, revision);
    }
}
