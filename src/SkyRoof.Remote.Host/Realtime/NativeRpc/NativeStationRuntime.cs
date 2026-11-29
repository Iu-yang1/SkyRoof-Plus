using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationRuntime(StationDeviceBridge bridge) : StationRuntime.StationRuntimeBase
{
    private StationRuntime.StationRuntimeClient Client => new(bridge.NativeChannel);
    public override async Task<StationRuntimeIdentity> Identify(StationRuntimeQuery request, ServerCallContext context)
    {
        using var call = Client.IdentifyAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }
    public override Task<StationDiagnostics> Diagnose(StationRuntimeQuery request, ServerCallContext context) =>
        Client.DiagnoseAsync(request, deadline: NativeRpcContext.Deadline(context),
            cancellationToken: context.CancellationToken).ResponseAsync;
}
