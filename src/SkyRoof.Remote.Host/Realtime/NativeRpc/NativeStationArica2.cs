using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationArica2(StationDeviceBridge bridge) : StationArica2.StationArica2Base
{
    private StationArica2.StationArica2Client Client => new(bridge.NativeChannel);
    public override Task<Arica2WorkspaceSnapshot> Read(Arica2ReadRequest request, ServerCallContext context) =>
        Client.ReadAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<Arica2WorkspaceSnapshot> Configure(Arica2MissionConfiguration request, ServerCallContext context) =>
        Client.ConfigureAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<Arica2WorkspaceSnapshot> Send(Arica2SendRequest request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, token =>
        {
            request.Principal = NativeRpcContext.Principal(context);
            return Client.SendAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: token).ResponseAsync;
        });

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<Arica2WorkspaceSnapshot> Stop(Arica2ReadRequest request, ServerCallContext context) =>
        Client.StopAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<Arica2WorkspaceSnapshot> NewCapture(Arica2ReadRequest request, ServerCallContext context) =>
        Client.NewCaptureAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;
}
