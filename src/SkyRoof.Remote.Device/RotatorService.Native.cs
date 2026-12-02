using System.Globalization;
using Grpc.Core;

namespace SkyRoof.Remote.Device;

public sealed partial class RotatorService
{
    private async Task SendNativePointAsync(Rc3040sMotorLink native, string command, long? revision, CancellationToken token)
    {
        if (managementReviewRequired)
            throw new RpcException(new Status(StatusCode.FailedPrecondition,
                "Controller management write/restart unconfirmed; read management and C2 before resuming motion."));
        string[] parts = command.Split(' ');
        double az = double.Parse(parts[1], CultureInfo.InvariantCulture);
        double el = double.Parse(parts[2], CultureInfo.InvariantCulture);
        ValidatePoint(new() { AzimuthDegrees = az, ElevationDegrees = el });
        var wire = _calibration.ToWire(az, el, _minAz, _maxAz, _minEl, _maxEl);
        try
        {
            await native.PointAsync(wire.Azimuth, wire.Elevation, () => revision is null || revision == Volatile.Read(ref _motionRevision), token);
        }
        catch (OperationCanceledException) when (revision != Volatile.Read(ref _motionRevision))
        { throw new RpcException(new Status(StatusCode.Aborted, "Native Point superseded by STOP.")); }
    }

    private async Task<string> ReadPositionWireAsync(CancellationToken token)
    {
        if (_native is { } native)
        {
            var raw = await native.ReadAsync(token);
            var position = _calibration.ToPhysical(raw);
            return FormattableString.Invariant($"{position.Azimuth}\n{position.Elevation}");
        }
        return await (_link ?? throw new IOException("Rotator endpoint not configured")).ReadPositionAsync(token);
    }
}
