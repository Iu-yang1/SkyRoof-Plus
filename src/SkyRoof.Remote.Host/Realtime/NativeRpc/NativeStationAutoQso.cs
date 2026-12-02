using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

[Authorize(Roles = "Operator,Administrator")]
public sealed class NativeStationAutoQso(StationDeviceBridge bridge) : StationAutoQso.StationAutoQsoBase
{
    private StationAutoQso.StationAutoQsoClient Client => new(bridge.NativeChannel);

    public override async Task<AutoQsoStatus> Start(AutoQsoStart request, ServerCallContext context)
    {
        await AutoQsoIdentity.BindAsync(context.GetHttpContext(), request);
        return await Client.StartAsync(request, deadline: NativeRpcContext.Deadline(context),
            cancellationToken: context.CancellationToken);
    }

    public override async Task<AutoQsoStatus> Status(AutoQsoQuery request, ServerCallContext context)
    {
        request.Owner = NativeRpcContext.Principal(context);
        return await Client.StatusAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
    }

    public override async Task<AutoQsoEvents> Events(AutoQsoQuery request, ServerCallContext context)
    {
        request.Owner = NativeRpcContext.Principal(context);
        return await Client.EventsAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
    }

    public override async Task<AutoQsoStatus> Stop(AutoQsoQuery request, ServerCallContext context)
    {
        request.Owner = NativeRpcContext.Principal(context);
        return await Client.StopAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
    }

    public override async Task<AutoQsoStatus> Renew(AutoQsoQuery request, ServerCallContext context)
    {
        request.Owner = NativeRpcContext.Principal(context);
        return await Client.RenewAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
    }

    public override async Task<AutoQsoStatus> Active(AutoQsoActiveQuery request, ServerCallContext context)
    {
        var status = await Client.ActiveAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        return status.Owner == NativeRpcContext.Principal(context) ? status : new();
    }
}
