using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationSignals(StationDeviceBridge bridge) : StationSignals.StationSignalsBase
{
    private StationSignals.StationSignalsClient Client => new(bridge.NativeChannel);
    public override Task Subscribe(StationSignalRequest request, IServerStreamWriter<StationSignalFrame> output, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, async token =>
        {
            using var call = Client.Subscribe(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: token);
            while (await call.ResponseStream.MoveNext(token))
                await output.WriteAsync(call.ResponseStream.Current, token);
            return true;
        });

}
