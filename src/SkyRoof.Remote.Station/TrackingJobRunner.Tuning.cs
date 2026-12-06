using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class TrackingJobRunner
{
    internal async Task<TrackingJobStatus> TuneAsync(TrackingJobTune input, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_request is null || !_status.Running || input.JobId != _status.JobId)
                throw new RpcException(new Status(StatusCode.FailedPrecondition, "Tracking job stopped or replaced."));
            var updated = _request.Clone();
            var config = updated.Tracking;
            if (config.CelestialTarget.Length != 0)
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Satellite RadioLink offsets require a satellite job."));
            var link = config.RadioLink ?? new RadioLinkProfile
            {
                DownlinkLowHz = config.DownlinkHz, UplinkLowHz = config.UplinkHz
            };
            ApplySampleRit(input, config, link);
            if (input.HasCalibrationKey && input.CalibrationKey != link.CalibrationKey)
            {
                link.CalibrationKey = input.CalibrationKey;
                link.ClearEchoCalibrationHz();
            }
            ApplyOffsets(link, input);
            config.RadioLink = link;
            store.LoadEchoCalibration(config);
            Validate(updated);
            if (input.HasEchoCalibrationHz) store.SaveEchoCalibration(link);
            if (updated.ResumeAfterRestart) store.Save(_status.JobId, updated);
            _request = updated;
            _afc = null;
            _status.Phase = "retuning";
            _status.Latest = null;
            _nextTick = 0;
            return Snapshot();
        }
        finally { _gate.Release(); }
    }

    private void ApplySampleRit(TrackingJobTune input, TrackingRequest config, RadioLinkProfile link)
    {
        bool cw = input.HasCwSampleRfHz || input.HasCwSampleUtcMilliseconds || input.ExpectedCwLink is not null;
        bool rx = input.HasRxSampleRfHz || input.HasRxSampleUtcMilliseconds || input.ExpectedRxLink is not null;
        if (!cw && !rx) return;
        bool complete = cw ? input.HasCwSampleRfHz && input.HasCwSampleUtcMilliseconds :
            input.HasRxSampleRfHz && input.HasRxSampleUtcMilliseconds;
        var expected = cw ? input.ExpectedCwLink : input.ExpectedRxLink;
        long utc = cw ? input.CwSampleUtcMilliseconds : input.RxSampleUtcMilliseconds;
        double rf = cw ? input.CwSampleRfHz : input.RxSampleRfHz;
        long age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - utc;
        if (cw && rx || !complete || expected is null || !link.Equals(expected) ||
            age is < 0 or > 15000 || !double.IsFinite(rf) || rf <= 0 || HasManualPatch(input))
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "RX sample expired or radio link changed; select a fresh observation."));
        var atSample = config.Clone();
        atSample.UtcUnixMilliseconds = utc;
        long nominal = tracking.Calculate(atSample).RxHz;
        if (nominal <= 0)
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "No downlink model at RX sample epoch."));
        link.RitHz += rf - nominal;
    }

    private static bool HasManualPatch(TrackingJobTune input) =>
        input.HasRitHz || input.HasXitHz || input.HasTransponderOffsetHz ||
        input.HasDownlinkManualHz || input.HasUplinkManualHz || input.HasDownlinkBaseOffsetHz ||
        input.HasUplinkBaseOffsetHz || input.HasEchoCalibrationHz || input.HasCalibrationKey || input.HasTxAfcEnabled;

    private static void ApplyOffsets(RadioLinkProfile link, TrackingJobTune input)
    {
        if (input.HasTransponderOffsetHz) link.TransponderOffsetHz = input.TransponderOffsetHz;
        if (input.HasRitHz) link.RitHz = input.RitHz;
        if (input.HasXitHz) link.XitHz = input.XitHz;
        if (input.HasDownlinkManualHz) link.DownlinkManualHz = input.DownlinkManualHz;
        if (input.HasUplinkManualHz) link.UplinkManualHz = input.UplinkManualHz;
        if (input.HasDownlinkBaseOffsetHz) link.DownlinkBaseOffsetHz = input.DownlinkBaseOffsetHz;
        if (input.HasUplinkBaseOffsetHz) link.UplinkBaseOffsetHz = input.UplinkBaseOffsetHz;
        if (input.HasEchoCalibrationHz) link.EchoCalibrationHz = input.EchoCalibrationHz;
        if (input.HasTxAfcEnabled) link.TxAfcEnabled = input.TxAfcEnabled;
    }
}
