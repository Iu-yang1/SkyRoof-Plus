using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationDevice : StationDevice.StationDeviceBase
{
    private readonly StationDeviceBridge bridge;
    public NativeStationDevice(StationDeviceBridge bridge) => this.bridge = bridge;
    private StationDevice.StationDeviceClient Client => new(bridge.NativeChannel);
    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<DeviceSnapshot> Execute(DeviceCommand request, ServerCallContext context)
    {
        request.SessionId = NativeRpcContext.Session(context);
        if (request.Operation is DeviceOperation.DeviceTrackFrequencies)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Use the station tracking job API."));
        using var call = Client.ExecuteAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return NativeRpcContext.Project(result, context);
    }

    public override async Task<DeviceSnapshot> Readback(DeviceReadbackRequest request, ServerCallContext context)
    {
        using var call = Client.ReadbackAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return NativeRpcContext.Project(result, context);
    }

    public override async Task<RadioParameterReply> ReadParameter(RadioParameterRequest request, ServerCallContext context) =>
        await Client.ReadParameterAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<RadioParameterReply> WriteParameter(RadioParameterRequest request, ServerCallContext context) =>
        await Client.WriteParameterAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<TimedTxProgress> ReadTimedTxProgress(TimedTxProgressRequest request, ServerCallContext context)
    {
        request.AuthorizedPrincipal = NativeRpcContext.Principal(context);
        return Client.ReadTimedTxProgressAsync(request, deadline: NativeRpcContext.Deadline(context),
            cancellationToken: context.CancellationToken).ResponseAsync;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<TimedTxReceipt> RunTimedTx(TimedTxRequest request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, async token =>
        {
            request.SessionId = NativeRpcContext.Session(context);
            request.AuthorizedPrincipal = NativeRpcContext.Principal(context);
            using var call = Client.RunTimedTxAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: token);
            var result = await call.ResponseAsync;
            return result;
        });

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<TxPcmReceipt> PushTxPcm(TxPcmChunk request, ServerCallContext context)
    {
        request.SessionId = NativeRpcContext.Session(context);
        using var call = Client.PushTxPcmAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<CwRadioStatus> GetCwStatus(CwStatusRequest request, ServerCallContext context)
    {
        using var call = Client.GetCwStatusAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<CwRadioStatus> SetCwSpeed(CwSpeedRequest request, ServerCallContext context)
    {
        using var call = Client.SetCwSpeedAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<CwSendReceipt> SendCw(CwSendRequest request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, async token =>
        {
            request.SessionId = NativeRpcContext.Session(context);
            using var call = Client.SendCwAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: token);
            var result = await call.ResponseAsync;
            return result;
        });

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<DeviceSnapshot> ReleaseSession(DeviceReleaseSessionRequest request, ServerCallContext context)
    {
        request.SessionId = NativeRpcContext.Session(context);
        using var call = Client.ReleaseSessionAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return NativeRpcContext.Project(result, context);
    }

}
