using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationTrackingJobs(StationDeviceBridge bridge) : StationTrackingJobs.StationTrackingJobsBase
{
    private StationTrackingJobs.StationTrackingJobsClient Client => new(bridge.NativeChannel);
    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<TrackingJobStatus> Start(TrackingJobStart request, ServerCallContext context)
    {
        using var call = Client.StartAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<TrackingJobStatus> Status(TrackingJobQuery request, ServerCallContext context)
    {
        using var call = Client.StatusAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<TrackingJobStatus> Stop(TrackingJobStop request, ServerCallContext context)
    {
        using var call = Client.StopAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<TrackingSnapshot> PredictAt(TrackingJobPredictionRequest request, ServerCallContext context)
    {
        using var call = Client.PredictAtAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<TrackingJobStatus> Tune(TrackingJobTune request, ServerCallContext context)
    {
        using var call = Client.TuneAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

}
