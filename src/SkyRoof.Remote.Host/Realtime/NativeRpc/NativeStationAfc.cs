using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationAfc(StationDeviceBridge bridge) : StationAfc.StationAfcBase
{
    private StationAfc.StationAfcClient Client => new(bridge.NativeChannel);
    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<AfcSessionStatus> Open(AfcOpenRequest request, ServerCallContext context)
    {
        using var call = Client.OpenAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<AfcSessionStatus> Update(AfcUpdateRequest request, ServerCallContext context)
    {
        using var call = Client.UpdateAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<AfcSessionStatus> Close(AfcCloseRequest request, ServerCallContext context)
    {
        using var call = Client.CloseAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

}
