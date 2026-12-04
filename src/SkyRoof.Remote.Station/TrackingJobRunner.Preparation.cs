using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class TrackingJobRunner
{
    private long? lastScheduleLos;
    private long nextPreparationAttempt;

    private async Task PrepareNextPassAsync(long now, CancellationToken ct)
    {
        if (schedule is not { } plan) return;
        if ((!plan.PreselectRadio && !plan.PrepositionRotator) || now < nextPreparationAttempt) return;
        nextPreparationAttempt = now + 1000;
        var next = plan.Passes.Where(p => p.StartUtcMs > now)
            .OrderBy(p => p.StartUtcMs).ThenByDescending(p => p.Priority)
            .ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
        if (next is null) return;
        if (scheduleStatus.PrepositionedPassId.Length > 0 && scheduleStatus.PrepositionedPassId != next.Id)
        {
            await StopRotatorAsync(ct);
            scheduleStatus.PrepositionedPassId = "";

        }
        if (plan.PreselectRadio && scheduleStatus.PreselectedPassId != next.Id &&
            (lastScheduleLos is null || now - lastScheduleLos.Value >= 30000))
            await PreselectRadioAsync(next, now, ct);
        if (plan.PrepositionRotator && next.Tracking.PointRotator &&
            scheduleStatus.PrepositionedPassId != next.Id && next.StartUtcMs - now <= 60000)
            await PrepositionAsync(next, ct);
        scheduleStatus.Detail = "";
        scheduleStatus.Phase = scheduleStatus.PrepositionedPassId.Length > 0 ? "prepositioning" :
            scheduleStatus.PreselectedPassId.Length > 0 ? "preselected" : "waiting";
    }

    private async Task PreselectRadioAsync(ScheduledPass pass, long now, CancellationToken ct)
    {
        var request = pass.Tracking.Clone();
        store.LoadEchoCalibration(request);
        request.UtcUnixMilliseconds = now;
        var prediction = tracking.Calculate(request);
        var radio = await device.Cat.ExecuteAsync(new DeviceCommand
        {
            Operation = DeviceOperation.DeviceTrackFrequencies, RequireRx = true,
            FrequencyHz = prediction.RxHz, TxFrequencyHz = prediction.TxHz
        }, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: ct);
        if (radio.StatusText != "preselection-deferred-tx")
            scheduleStatus.PreselectedPassId = pass.Id;
    }

    private async Task PrepositionAsync(ScheduledPass pass, CancellationToken ct)
    {
        var request = pass.Tracking.Clone();
        request.UtcUnixMilliseconds = pass.StartUtcMs;
        var aos = tracking.Calculate(request);
        if (!PointingAllowed()) return;
        try
        {
            aos.ElevationDegrees = Math.Max(0, aos.ElevationDegrees);
            var point = tracking.BuildTrackingPoint(request, aos, pass.SkyPath, ct);
            if (!PointingAllowed()) return;
            _rotatorNeedsStop = true;
            scheduleStatus.PrepositionedPassId = pass.Id;
            await device.Rotator.PointAsync(point, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: ct);
        }
        catch
        {
            scheduleStatus.PrepositionedPassId = "";
            throw;
        }
    }
}
