using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeDeviceRotator(StationDeviceBridge bridge) : DeviceRotator.DeviceRotatorBase
{
    private DeviceRotator.DeviceRotatorClient Client => new(bridge.NativeChannel);
    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<RotatorPosition> Point(RotatorPoint request, ServerCallContext context)
    {
        using var call = Client.PointAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<RotatorPosition> Read(RotatorRead request, ServerCallContext context)
    {
        using var call = Client.ReadAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<RotatorPosition> Stop(RotatorRead request, ServerCallContext context)
    {
        using var call = Client.StopAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<Rc3040sManagementReply> ManageRc3040s(Rc3040sManagementRequest request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, async token =>
        {
            using var call = Client.ManageRc3040sAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: token);
            return await call.ResponseAsync;
        });

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<RotatorPosition> Park(RotatorParkRequest request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, async token =>
        {
            using var call = Client.ParkAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: token);
            var result = await call.ResponseAsync;
            return result;
        });

}
