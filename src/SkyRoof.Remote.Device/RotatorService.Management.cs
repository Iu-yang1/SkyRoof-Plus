using Grpc.Core;
using SkyRoof.NativeRotator;
using SkyRoof.Remote.Ipc;
using System.Net.Sockets;
using MotorPosition = SkyRoof.Remote.Ipc.RotatorPosition;

namespace SkyRoof.Remote.Device;

public sealed partial class RotatorService
{
    private bool managementReviewRequired;

    public override async Task<Rc3040sManagementReply> ManageRc3040s(Rc3040sManagementRequest request, ServerCallContext context)
    {
        if (_native is not { } motor || _nativeHost is not { } host)
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Configure rc3040s-lan motor dialect first."));
        var token = context.CancellationToken;
        Interlocked.Increment(ref _motionRevision);
        await _gate.WaitAsync(token);
        try
        {
            var feedback = await StopAndReadMotorAsync(motor, token);
            return await ManageStoppedRc3040sAsync(host, motor, request, feedback, token);
        }
        catch (ArgumentException error)
        { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
        catch (Exception error) when (error is IOException or SocketException or System.Net.WebSockets.WebSocketException or TimeoutException or InvalidOperationException)
        { throw new RpcException(new Status(StatusCode.Unavailable, error.Message)); }
        finally
        {
            // Discard Point/PARK requests queued during management.
            Interlocked.Increment(ref _motionRevision);
            _gate.Release();
        }
    }

    private async Task<Rc3040sManagementReply> ManageStoppedRc3040sAsync(string host, Rc3040sMotorLink motor,
        Rc3040sManagementRequest request, MotorPosition feedback, CancellationToken token)
    {
        if (request.Operation == "calibration-sample")
            return CalibrationSample(request, feedback);
        if (request.Operation == "read")
        {
            var snapshot = await Rc3040sManagementService.ReadAsync(host, true, token);
            if (snapshot.Firmware is not null && snapshot.DeviceIdSuffix is not null &&
                snapshot.AzRaw.HasValue && snapshot.ElRaw.HasValue)
                managementReviewRequired = false;
            return ProjectManagement(snapshot, feedback);
        }
        if (request.Operation is not ("speed-az" or "speed-el" or "restart"))
            throw new ArgumentException("Unknown RC-3040S management operation.");
        if (string.IsNullOrWhiteSpace(request.ExpectedFirmware) || string.IsNullOrWhiteSpace(request.ExpectedIdSuffix))
            throw new ArgumentException("Read the connected controller identity before writing.");
        if (request.Operation == "restart")
        {
            managementReviewRequired = true;
            await Rc3040sManagementService.RestartAsync(host, request.ExpectedFirmware, request.ExpectedIdSuffix, token);
            return new() { Outcome = "restart-sent", CommandAttempted = true,
                Detail = "RESET sent; controller restart and physical position not yet verified." };
        }
        var result = await Rc3040sManagementService.SaveSpeedAsync(host, request.Operation == "speed-az",
            request.SpeedRaw, token, onCommandAttempt: () => managementReviewRequired = true,
            expectedFirmware: request.ExpectedFirmware, expectedIdSuffix: request.ExpectedIdSuffix);
        var receipt = ProjectManagement(result.After ?? result.Before, feedback);
        receipt.Outcome = result.Outcome.ToString();
        receipt.Detail = result.Detail;
        receipt.CommandAttempted = result.CommandAttempted;
        if (result.CommandAttempted)
        {
            receipt.MotorFeedback = await StopAndReadMotorAsync(motor, token);
            if (result.Outcome is Rc3040sManagementService.SpeedWriteOutcome.Applied or
                Rc3040sManagementService.SpeedWriteOutcome.Unchanged)
                managementReviewRequired = false;
        }
        return receipt;
    }

    private async Task<MotorPosition> StopAndReadMotorAsync(Rc3040sMotorLink motor, CancellationToken token)
    {
        await motor.StopAsync(token);
        var first = await motor.ReadAsync(token);
        await Task.Delay(350, token);
        var second = await motor.ReadAsync(token);
        if (first != second)
            throw new IOException("Controller position is changing; STOP is not confirmed stationary by C2.");
        var position = new MotorPosition { AzimuthDegrees = second.Azimuth, ElevationDegrees = second.Elevation,
            ReadbackFresh = true, HasPosition = true, StopTransmitted = true };
        var calibrated = _calibration.ToPhysical(second);
        var cached = position.Clone();
        cached.AzimuthDegrees = calibrated.Azimuth;
        cached.ElevationDegrees = calibrated.Elevation;
        lock (_feedbackSync) _lastReadback = cached;
        return position;
    }

    private static Rc3040sManagementReply ProjectManagement(Rc3040sManagementService.Snapshot snapshot, MotorPosition feedback)
    {
        var receipt = new Rc3040sManagementReply { Firmware = snapshot.Firmware ?? "",
            IdSuffix = snapshot.DeviceIdSuffix ?? "", Mode = snapshot.Mode ?? "", Travel = snapshot.Travel ?? "",
            Outcome = "read", MotorFeedback = feedback };
        if (snapshot.AzRaw is int az) receipt.AzSpeedRaw = az;
        if (snapshot.ElRaw is int el) receipt.ElSpeedRaw = el;
        return receipt;
    }

    private static Rc3040sManagementReply CalibrationSample(Rc3040sManagementRequest request, MotorPosition feedback)
    {
        if (!double.IsFinite(request.MeasuredAzimuth) || request.MeasuredAzimuth is < 0 or > 450 ||
            !double.IsFinite(request.MeasuredElevation) || request.MeasuredElevation is < 0 or > 180)
            throw new ArgumentException("Enter independently measured mechanical angles.");
        return new() { Outcome = "calibration-sample", MotorFeedback = feedback,
            AzimuthCorrection = request.MeasuredAzimuth - feedback.AzimuthDegrees,
            ElevationCorrection = request.MeasuredElevation - feedback.ElevationDegrees,
            Detail = "Independent measurement minus raw C2. Save the corrections in station hardware AZ/EL_OFFSET_DEG, then restart Device. No firmware write." };
    }
}
