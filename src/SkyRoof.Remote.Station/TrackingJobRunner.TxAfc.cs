using Grpc.Core;
using SkyRoof.Orbit.Contracts;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed record StationFt4EchoReference(string JobId, long Slot, string Message,
    RadioLinkProfile Link, bool CorrectDownlink, bool CorrectUplink, double ExpectedHz, double Response,
    double RxAfcHz);
internal sealed record StationFt4Plan(long FrequencyHz, string Mode, StationFt4EchoReference? Echo);

public sealed partial class TrackingJobRunner
{
    internal async Task<StationFt4Plan> PrepareFt4Async(string jobId, long slot, long target,
        string message, double audio, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_request is not { Tracking: { } source } || !_status.Running ||
                jobId != _status.JobId || source.CelestialTarget.Length != 0)
                throw new RpcException(new Status(StatusCode.FailedPrecondition, "Select an active satellite tracking job."));
            var request = source.Clone();
            request.UtcUnixMilliseconds = target / 1_000_000;
            var prediction = tracking.Calculate(request);
            if (prediction.TxHz <= 0 || prediction.ElevationDegrees < request.ElevationMaskDegrees)
                throw new RpcException(new Status(StatusCode.FailedPrecondition, "Satellite uplink unavailable at the TX slot."));
            var link = request.RadioLink;
            bool invert = link?.Inverting == true;
            string rxMode = _status.Latest?.ActualRxMode ?? "";
            int axis = rxMode.StartsWith("LSB", StringComparison.OrdinalIgnoreCase) ? -1 : 1;
            int txAxis = invert ? -axis : axis;
            string mode = txAxis < 0 ? "LSB-D" : "USB-D";
            StationFt4EchoReference? reference = null;
            if (link is { TxAfcEnabled: true, DownlinkLowHz: > 0, DownlinkHighHz: > 0,
                    UplinkLowHz: > 0, UplinkHighHz: > 0 } &&
                link.DownlinkLowHz != link.DownlinkHighHz &&
                (rxMode.StartsWith("USB", StringComparison.OrdinalIgnoreCase) ||
                 rxMode.StartsWith("LSB", StringComparison.OrdinalIgnoreCase)))
            {
                double factor = prediction.RangeRateMetresPerSecond / 299_792_458.0;
                reference = new(jobId, slot, message, link.Clone(), request.CorrectDownlink,
                    request.CorrectUplink, audio,
                    EchoCalibrationMath.Response(invert, axis, factor, request.CorrectUplink),
                    _status.Latest?.AfcCorrectionHz ?? 0);
            }
            return new(prediction.TxHz, mode, reference);
        }
        finally { _gate.Release(); }
    }

    internal async Task ApplyFt4EchoAsync(StationFt4EchoReference reference, double audio, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_request is not { Tracking: { RadioLink: { } link } current } ||
                !_status.Running || _status.JobId != reference.JobId ||
                !link.TxAfcEnabled || !link.Equals(reference.Link) ||
                current.CorrectDownlink != reference.CorrectDownlink ||
                current.CorrectUplink != reference.CorrectUplink ||
                Math.Abs((_status.Latest?.AfcCorrectionHz ?? 0) - reference.RxAfcHz) > 1 ||
                !EchoCalibrationMath.TryUpdate(link.EchoCalibrationHz, audio - reference.ExpectedHz,
                    reference.Response, out long next)) return;
            var updated = _request.Clone();
            updated.Tracking.RadioLink.EchoCalibrationHz = next;
            Validate(updated);
            store.SaveEchoCalibration(updated.Tracking.RadioLink);
            if (updated.ResumeAfterRestart) store.Save(_status.JobId, updated);
            _request = updated;
            _nextTick = 0;
            logger.LogInformation("FT4 TX AFC slot {Slot}: base calibration {Hz} Hz", reference.Slot, next);
        }
        finally { _gate.Release(); }
    }
}
