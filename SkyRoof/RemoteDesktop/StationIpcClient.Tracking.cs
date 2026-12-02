using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient
{
    public Task<CatalogSearchResult> SearchCatalogAsync(string query, CancellationToken token) =>
        catalog.SearchAsync(new CatalogSearchRequest { Query = query, Limit = 50 }, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;

    public Task<GroundTrackResult> GroundTrackAsync(GroundTrackRequest request, CancellationToken token) =>
        predictor.GroundTrackAsync(request, deadline: DateTime.UtcNow.AddSeconds(30), cancellationToken: token).ResponseAsync;

    public Task<StationTargetGroups> ListGroupsAsync(CancellationToken token) =>
        predictor.ListGroupsAsync(new(), deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: token).ResponseAsync;
    public Task<StationTargetGroups> SaveGroupAsync(StationGroupMutation request, CancellationToken token) =>
        predictor.SaveGroupAsync(request, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token).ResponseAsync;
    public Task<PassSchedulePlan> PlanGroupAsync(StationGroupSearch request, CancellationToken token) =>
        predictor.PlanGroupAsync(request, deadline: DateTime.UtcNow.AddMinutes(5), cancellationToken: token).ResponseAsync;

    public Task<PassSearchResult> PlanPassesAsync(PassSearchRequest request, CancellationToken token) =>
        predictor.PlanPassesAsync(request, deadline: DateTime.UtcNow.AddMinutes(2), cancellationToken: token).ResponseAsync;

    public Task<TrackingSnapshot> PredictAsync(TrackingRequest request, CancellationToken token) =>
        predictor.PredictAsync(request, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;

    public Task<PassScheduleStatus> StartScheduleAsync(PassSchedulePlan request, CancellationToken token) =>
        tracking.StartScheduleAsync(request, deadline: DateTime.UtcNow.AddMinutes(2), cancellationToken: token).ResponseAsync;
    public Task<PassScheduleStatus> GetScheduleAsync(CancellationToken token) =>
        tracking.GetScheduleAsync(new(), deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: token).ResponseAsync;
    public Task<PassScheduleStatus> StopScheduleAsync(string id, CancellationToken token) =>
        tracking.StopScheduleAsync(new TrackingJobStop { JobId = id }, deadline: DateTime.UtcNow.AddSeconds(30), cancellationToken: token).ResponseAsync;

    public Task<TrackingJobStatus> StartTrackingAsync(TrackingRequest request, bool resume, CancellationToken token) =>
        tracking.StartAsync(new TrackingJobStart { Tracking = request, IntervalMilliseconds = 1000, ResumeAfterRestart = resume },
            deadline: DateTime.UtcNow.AddSeconds(12), cancellationToken: token).ResponseAsync;

    public Task<TrackingJobStatus> TuneTrackingAsync(TrackingJobTune request, CancellationToken token) =>
        tracking.TuneAsync(request, deadline: DateTime.UtcNow.AddSeconds(30), cancellationToken: token).ResponseAsync;

    public Task<TrackingJobStatus> StopTrackingAsync(string jobId, CancellationToken token) =>
        tracking.StopAsync(new TrackingJobStop { JobId = jobId }, deadline: DateTime.UtcNow.AddSeconds(12), cancellationToken: token).ResponseAsync;

    public Task<RotatorPosition> ParkAsync(RotatorParkRequest request, CancellationToken token) =>
        rotator.ParkAsync(request, deadline: DateTime.UtcNow.AddMinutes(10), cancellationToken: token).ResponseAsync;
}
