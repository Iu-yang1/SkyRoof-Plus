using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class TrackingJobRunner
{
    private PassSchedulePlan? schedule;
    private long nextElevationSelection;
    private PassScheduleStatus scheduleStatus = new() { Phase = "idle" };

    public async Task<PassScheduleStatus> StartScheduleAsync(PassSchedulePlan plan, CancellationToken ct)
    {
        ValidateSchedule(plan, ct);
        await _gate.WaitAsync(ct);
        try
        {
            await EndScheduleLockedAsync(ct);
            await ClearTrackingLockedAsync(ct);
            string id = Guid.NewGuid().ToString("N");
            if (plan.ResumeAfterRestart) store.SaveSchedule(id, plan);
            else store.Clear();
            ActivateSchedule(id, plan);
            return scheduleStatus.Clone();
        }
        finally { _gate.Release(); }
    }

    private void ValidateSchedule(PassSchedulePlan plan, CancellationToken ct)
    {
        if (plan.Passes.Count == 0 || plan.Passes.Select(p => p.Id).Distinct().Count() != plan.Passes.Count)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Schedule requires unique pass IDs."));
        if (plan.HighestElevation && plan.HasElevationHysteresisDegrees &&
            (!double.IsFinite(plan.ElevationHysteresisDegrees) || plan.ElevationHysteresisDegrees < 0))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid elevation hysteresis."));
        foreach (var pass in plan.Passes)
        {
            ct.ThrowIfCancellationRequested();
            if (pass.Id.Length == 0 || pass.Tracking is null || pass.EndUtcMs <= pass.StartUtcMs ||
                (pass.RecordAudio && pass.RecordIq) || pass.StartUtcMs < 0 || pass.EndUtcMs > 253402300799999)
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid scheduled pass."));
            Validate(new TrackingJobStart { Tracking = pass.Tracking, IntervalMilliseconds = 1000 });
        }
    }

    private void ActivateSchedule(string id, PassSchedulePlan plan)
    {
        schedule = plan.Clone();
        nextElevationSelection = 0;
        lastScheduleLos = null;
        nextPreparationAttempt = 0;
        scheduleStatus = new PassScheduleStatus { Id = id, Running = true, Phase = "waiting",
            ResumeAfterRestart = plan.ResumeAfterRestart };
        scheduleStatus.Passes.AddRange(schedule.Passes);
        _pointingJob = ScheduledPointingOwner();
    }

    public async Task<PassScheduleStatus> GetScheduleAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return scheduleStatus.Clone(); }
        finally { _gate.Release(); }
    }

    public async Task<PassScheduleStatus> StopScheduleAsync(string id, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (id == scheduleStatus.Id) await EndScheduleLockedAsync(ct);
            return scheduleStatus.Clone();
        }
        finally { _gate.Release(); }
    }

    private async Task EndScheduleLockedAsync(CancellationToken ct)
    {
        if (schedule is null) return;
        store.Clear();
        schedule = null;
        scheduleStatus.Running = false;
        scheduleStatus.Phase = "stopped";
        scheduleStatus.ActivePassId = "";
        scheduleStatus.PreselectedPassId = "";
        scheduleStatus.PrepositionedPassId = "";
        try { await ClearTrackingLockedAsync(ct); }
        catch (RpcException error) { scheduleStatus.Detail = error.Status.Detail; }
    }

    private async Task ClearTrackingLockedAsync(CancellationToken ct)
    {
        _request = null;
        _afc = null;
        _pointingJob = ScheduledPointingOwner();
        _status = new TrackingJobStatus { Phase = "stopped" };
        try
        {
            if (scheduleStatus.RecordingId.Length > 0)
            {
                await recorder.EndAsync(ct, expectedId: scheduleStatus.RecordingId);
                scheduleStatus.RecordingId = "";
            }
        }
        finally { if (_rotatorNeedsStop) await StopRotatorAsync(ct); }
    }

    private async Task TickScheduleAsync(CancellationToken ct)
    {
        if (schedule is null) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var active = schedule.Passes.FirstOrDefault(p => p.Id == scheduleStatus.ActivePassId);
        if (schedule.HighestElevation && now < nextElevationSelection && active is not null && now < active.EndUtcMs) return;
        if (schedule.HighestElevation) nextElevationSelection = now + 1000;
        try
        {
            var target = PassScheduleSelection.Choose(schedule, now, active?.Id ?? "", pass =>
            {
                var request = pass.Tracking.Clone();
                request.UtcUnixMilliseconds = now;
                return tracking.Calculate(request).ElevationDegrees;
            });
            if (target?.Id == active?.Id && target is not null) return;
            if (active is not null)
            {
                lastScheduleLos = active.EndUtcMs;
                await ClearTrackingLockedAsync(ct);
                scheduleStatus.PreselectedPassId = "";
                scheduleStatus.PrepositionedPassId = "";
            }
            else if (_rotatorNeedsStop && scheduleStatus.PrepositionedPassId.Length == 0)
                await ClearTrackingLockedAsync(ct);
            scheduleStatus.ActivePassId = "";
            if (target is null)
            {
                scheduleStatus.Phase = schedule.Passes.Any(p => p.EndUtcMs > now) ? "waiting" : "completed";
                if (scheduleStatus.Phase == "completed")
                {
                    await ClearTrackingLockedAsync(ct);
                    store.Clear(); schedule = null; scheduleStatus.Running = false; _pointingJob = null;
                    scheduleStatus.PreselectedPassId = ""; scheduleStatus.PrepositionedPassId = "";
                }
                else await PrepareNextPassAsync(now, ct);
                return;
            }
            if (_rotatorNeedsStop && scheduleStatus.PrepositionedPassId != target.Id)
                await ClearTrackingLockedAsync(ct);
            scheduleStatus.PreselectedPassId = "";
            scheduleStatus.PrepositionedPassId = "";
            Activate(Guid.NewGuid().ToString("N"), new TrackingJobStart
            { Tracking = target.Tracking, IntervalMilliseconds = 1000 });
            scheduleStatus.ActivePassId = target.Id;
            scheduleStatus.Phase = "tracking";
            scheduleStatus.Detail = "";
            if (target.RecordAudio || target.RecordIq)
            {
                try
                {
                    var recording = await recorder.BeginAsync(target.RecordIq ? StationSignalKind.StationSignalIqCf32 :
                        StationSignalKind.StationSignalRxAudio, false, ct);
                    scheduleStatus.RecordingId = recording.Id;
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                { scheduleStatus.Detail = "Recording: " + error.Message; }
            }
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            scheduleStatus.Phase = "device-error";
            scheduleStatus.Detail = error.Message;
            logger.LogWarning(error, "Scheduled pass transition failed");
        }
    }
}
