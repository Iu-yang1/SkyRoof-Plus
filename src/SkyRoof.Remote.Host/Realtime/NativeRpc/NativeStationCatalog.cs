using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationCatalog(StationDeviceBridge bridge) : StationCatalog.StationCatalogBase
{
    private StationCatalog.StationCatalogClient Client => new(bridge.NativeChannel);
    public override async Task<CatalogSearchResult> Search(CatalogSearchRequest request, ServerCallContext context)
    {
        using var call = Client.SearchAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

}
