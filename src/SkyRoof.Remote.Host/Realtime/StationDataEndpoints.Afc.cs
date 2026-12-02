using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static partial class StationDataEndpoints
{
    private static void MapAfc(RouteGroupBuilder group)
    {
        group.MapGet("/afc/status", (HttpContext c, StationDeviceBridge b) =>
            QueryAsync(c, async t => await new StationAfcCapture.StationAfcCaptureClient(b.NativeChannel).StatusAsync(new(),
                deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: t)));
        group.MapGet("/afc/endpoints", (HttpContext c, StationDeviceBridge b) =>
            QueryAsync(c, async t => await new StationAfcCapture.StationAfcCaptureClient(b.NativeChannel).EndpointsAsync(new(),
                deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: t)));
        group.MapGet("/tracking/status", (HttpContext c, StationDeviceBridge b) =>
            QueryAsync(c, async t => await new StationTrackingJobs.StationTrackingJobsClient(b.NativeChannel).StatusAsync(new(),
                deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: t)));
        group.MapPost("/afc/start", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<AfcCaptureStart>(c, true, async (r, t) =>
                await new StationAfcCapture.StationAfcCaptureClient(b.NativeChannel).StartAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: t)));
        group.MapPost("/afc/retarget", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<AfcCaptureTarget>(c, true, async (r, t) =>
                await new StationAfcCapture.StationAfcCaptureClient(b.NativeChannel).RetargetAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: t)));
        group.MapPost("/afc/stop", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<AfcCaptureQuery>(c, true, async (r, t) =>
                await new StationAfcCapture.StationAfcCaptureClient(b.NativeChannel).StopAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: t)));
    }
}
