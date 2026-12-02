using Grpc.Core;
using Microsoft.AspNetCore.SignalR;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed record RemoteRotatorPosition(double AzimuthDegrees, double ElevationDegrees,
    bool ReadbackFresh, bool StopTransmitted, bool HasPosition);

public sealed record RemoteRc3040sManagement(string Firmware, string IdSuffix, int? AzSpeedRaw, int? ElSpeedRaw,
    string Mode, string Travel, string Outcome, string Detail, bool CommandAttempted,
    double? AzimuthCorrection, double? ElevationCorrection, RemoteRotatorPosition? MotorFeedback);

public sealed record RemoteParkWaypoint(double AzimuthDegrees, double ElevationDegrees);

public sealed partial class StationDeviceBridge
{
    private DeviceRotator.DeviceRotatorClient RotatorClient => new(_channel.Value);

    public async Task<RemoteRotatorPosition> ReadRotatorAsync(CancellationToken token) =>
        await RotatorCommandAsync((client, ct) =>
            client.ReadAsync(new RotatorRead(), deadline: DateTime.UtcNow.AddSeconds(6),
                cancellationToken: ct).ResponseAsync, token);

    public async Task<RemoteRotatorPosition> PointRotatorAsync(double az, double el,
        CancellationToken token) =>
        await RotatorCommandAsync((client, ct) =>
            client.PointAsync(new RotatorPoint { AzimuthDegrees = az, ElevationDegrees = el },
                deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: ct).ResponseAsync, token);

    public async Task<RemoteRotatorPosition> ParkRotatorAsync(
        IReadOnlyList<RemoteParkWaypoint> waypoints, CancellationToken token)
    {
        var request = new RotatorParkRequest
        {
            ToleranceDegrees = 0.8,
            SegmentTimeoutSeconds = 180
        };
        request.Waypoints.AddRange(waypoints.Select(point => new RotatorPoint
        {
            AzimuthDegrees = point.AzimuthDegrees,
            ElevationDegrees = point.ElevationDegrees
        }));
        return await RotatorCommandAsync((client, ct) =>
            client.ParkAsync(request, cancellationToken: ct).ResponseAsync, token);
    }

    public async Task<RemoteRotatorPosition> StopRotatorAsync(CancellationToken token) =>
        await RotatorCommandAsync((client, ct) =>
            client.StopAsync(new RotatorRead(), deadline: DateTime.UtcNow.AddSeconds(35),
                cancellationToken: ct).ResponseAsync, token);

    public async Task<RemoteRc3040sManagement> ManageRc3040sAsync(Rc3040sManagementRequest request, CancellationToken token)
    {
        try
        {
            var value = await RotatorClient.ManageRc3040sAsync(request, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: token);
            var motor = value.MotorFeedback;
            return new(value.Firmware, value.IdSuffix, value.HasAzSpeedRaw ? value.AzSpeedRaw : null,
                value.HasElSpeedRaw ? value.ElSpeedRaw : null, value.Mode, value.Travel, value.Outcome,
                value.Detail, value.CommandAttempted, value.HasAzimuthCorrection ? value.AzimuthCorrection : null,
                value.HasElevationCorrection ? value.ElevationCorrection : null, motor is null ? null :
                new RemoteRotatorPosition(motor.AzimuthDegrees, motor.ElevationDegrees, motor.ReadbackFresh,
                    motor.StopTransmitted, motor.HasPosition));
        }
        catch (RpcException error) { throw new HubException("RC-3040S: " + error.Status.Detail); }
    }

    private async Task<RemoteRotatorPosition> RotatorCommandAsync(
        Func<DeviceRotator.DeviceRotatorClient, CancellationToken, Task<RotatorPosition>> action,
        CancellationToken token)
    {
        try
        {
            var result = await action(RotatorClient, token);
            return new RemoteRotatorPosition(result.AzimuthDegrees, result.ElevationDegrees,
                result.ReadbackFresh, result.StopTransmitted, result.HasPosition);
        }
        catch (RpcException ex)
        {
            throw new HubException("Rotator: " + ex.Status.Detail);
        }
    }
}
