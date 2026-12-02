using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationAfcCapture(StationDeviceBridge bridge) : StationAfcCapture.StationAfcCaptureBase
{
    private StationAfcCapture.StationAfcCaptureClient Client => new(bridge.NativeChannel);
    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<AfcCaptureStatus> Start(AfcCaptureStart request, ServerCallContext context)
    {
        using var call = Client.StartAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<AfcCaptureStatus> Status(AfcCaptureQuery request, ServerCallContext context)
    {
        using var call = Client.StatusAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<AfcCaptureStatus> Retarget(AfcCaptureTarget request, ServerCallContext context)
    {
        using var call = Client.RetargetAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<AfcEndpointList> Endpoints(AfcCaptureQuery request, ServerCallContext context)
    {
        using var call = Client.EndpointsAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<AfcCaptureStatus> Stop(AfcCaptureQuery request, ServerCallContext context)
    {
        using var call = Client.StopAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

}
