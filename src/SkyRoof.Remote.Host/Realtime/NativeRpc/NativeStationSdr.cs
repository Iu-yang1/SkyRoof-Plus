using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationSdr(StationDeviceBridge bridge) : StationSdr.StationSdrBase
{
    private StationSdr.StationSdrClient Client => new(bridge.NativeChannel);
    public override async Task<SdrStatus> Read(SdrStatusRequest request, ServerCallContext context)
    {
        using var call = Client.ReadAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<SdrStatus> Start(SdrCaptureRequest request, ServerCallContext context)
    {
        using var call = Client.StartAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<SdrStatus> Stop(SdrStatusRequest request, ServerCallContext context)
    {
        using var call = Client.StopAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

}
