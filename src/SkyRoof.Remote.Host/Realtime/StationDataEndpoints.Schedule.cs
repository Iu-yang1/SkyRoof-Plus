using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static partial class StationDataEndpoints
{
    private static void MapSchedule(RouteGroupBuilder group)
    {
        group.MapGet("/schedule", (HttpContext c, StationDeviceBridge b) =>
            QueryAsync(c, async t => await new StationTrackingJobs.StationTrackingJobsClient(b.NativeChannel)
                .GetScheduleAsync(new(), deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: t)));
        group.MapPost("/schedule/start", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<PassSchedulePlan>(c, true, async (r, t) => await new StationTrackingJobs.StationTrackingJobsClient(b.NativeChannel)
                .StartScheduleAsync(r, deadline: DateTime.UtcNow.AddMinutes(2), cancellationToken: t)));
        group.MapPost("/schedule/stop", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<TrackingJobStop>(c, true, async (r, t) => await new StationTrackingJobs.StationTrackingJobsClient(b.NativeChannel)
                .StopScheduleAsync(r, deadline: DateTime.UtcNow.AddSeconds(30), cancellationToken: t)));
    }
}
