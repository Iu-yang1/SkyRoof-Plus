using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed class TrackingJobsService(TrackingJobRunner runner) : StationTrackingJobs.StationTrackingJobsBase
{
    public override Task<PassScheduleStatus> StartSchedule(PassSchedulePlan request, ServerCallContext context) =>
        runner.StartScheduleAsync(request, context.CancellationToken);
    public override Task<PassScheduleStatus> GetSchedule(TrackingJobQuery request, ServerCallContext context) =>
        runner.GetScheduleAsync(context.CancellationToken);
    public override Task<PassScheduleStatus> StopSchedule(TrackingJobStop request, ServerCallContext context) =>
        runner.StopScheduleAsync(request.JobId, context.CancellationToken);

    public override Task<TrackingJobStatus> Start(TrackingJobStart request, ServerCallContext context) =>
        runner.StartJobAsync(request, context.CancellationToken);

    public override Task<TrackingJobStatus> Status(TrackingJobQuery request, ServerCallContext context) =>
        runner.GetStatusAsync(context.CancellationToken);

    public override Task<TrackingSnapshot> PredictAt(TrackingJobPredictionRequest request, ServerCallContext context) =>
        runner.PredictAtAsync(request, context.CancellationToken);

    public override Task<TrackingJobStatus> Tune(TrackingJobTune request, ServerCallContext context) =>
        runner.TuneAsync(request, context.CancellationToken);

    public override Task<TrackingJobStatus> Stop(TrackingJobStop request, ServerCallContext context) =>
        runner.StopJobAsync(request.JobId, context.CancellationToken);
}
