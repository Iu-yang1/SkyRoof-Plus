using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static partial class StationDataEndpoints
{
    private static void MapGroups(RouteGroupBuilder group)
    {
        group.MapGet("/groups", (HttpContext c, StationDeviceBridge b) =>
            QueryAsync(c, async t => await new StationTracking.StationTrackingClient(b.NativeChannel)
                .ListGroupsAsync(new(), deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: t)));
        group.MapPost("/groups/save", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<StationGroupMutation>(c, true, async (r, t) => await new StationTracking.StationTrackingClient(b.NativeChannel)
                .SaveGroupAsync(r, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: t)));
        group.MapPost("/groups/plan", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<StationGroupSearch>(c, false, async (r, t) => await new StationTracking.StationTrackingClient(b.NativeChannel)
                .PlanGroupAsync(r, deadline: DateTime.UtcNow.AddMinutes(5), cancellationToken: t)));
    }
}
