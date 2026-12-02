using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class TrackingJobRunner
{
    // A direct frequency edit must be reflected in the active model, not
    // overwritten by its next tick. All external edits share the job gate.
    internal async Task<DeviceSnapshot> ManualTuneAsync(DeviceCommand command, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var updated = _request?.Clone();
            TrackingSnapshot? nominal = null;
            if (updated is not null)
            {
                updated.Tracking.UtcUnixMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                nominal = tracking.Calculate(updated.Tracking);
            }
            var actual = await device.Cat.ExecuteAsync(command, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: ct);
            if (updated is null || nominal is null) return actual;
            bool rx = command.Operation == DeviceOperation.DeviceRxFrequency;
            if (rx && nominal.RxHz > 0)
                AddManualOffset(updated.Tracking, true, actual.RxFrequencyHz - nominal.RxHz);
            if (!rx && nominal.TxHz > 0)
                AddManualOffset(updated.Tracking, false, actual.TxFrequencyHz - nominal.TxHz);
            if (!actual.SupportsDuplexFrequencies && nominal.RxHz > 0 && nominal.TxHz > 0)
            {
                if (rx) AddManualOffset(updated.Tracking, false, actual.TxFrequencyHz - nominal.TxHz);
                else AddManualOffset(updated.Tracking, true, actual.RxFrequencyHz - nominal.RxHz);
            }
            Validate(updated);
            if (updated.ResumeAfterRestart) store.Save(_status.JobId, updated);
            _request = updated;
            _afc = null;
            _status.Latest = null;
            _status.Phase = "retuning";
            _nextTick = 0;
            return actual;
        }
        finally { _gate.Release(); }
    }

    private static void AddManualOffset(TrackingRequest request, bool rx, long delta)
    {
        if (request.CelestialTarget.Length > 0)
        {
            if (rx) request.EmeRxManualHz += delta;
            else request.EmeTxManualHz += delta;
            return;
        }
        request.RadioLink ??= new RadioLinkProfile
        {
            DownlinkLowHz = request.DownlinkHz, UplinkLowHz = request.UplinkHz
        };
        if (rx) request.RadioLink.DownlinkManualHz += delta;
        else request.RadioLink.UplinkManualHz += delta;
    }
}
