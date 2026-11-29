using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationTracking(StationDeviceBridge bridge) : StationTracking.StationTrackingBase
{
    private StationTracking.StationTrackingClient Client => new(bridge.NativeChannel);
    public override async Task<TrackingSnapshot> Predict(TrackingRequest request, ServerCallContext context)
    {
        using var call = Client.PredictAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<PassSearchResult> PlanPasses(PassSearchRequest request, ServerCallContext context)
    {
        using var call = Client.PlanPassesAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<GroundTrackResult> GroundTrack(GroundTrackRequest request, ServerCallContext context)
    {
        using var call = Client.GroundTrackAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<TrackingSnapshot> Apply(TrackingRequest request, ServerCallContext context)
    {
        using var call = Client.ApplyAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

}
