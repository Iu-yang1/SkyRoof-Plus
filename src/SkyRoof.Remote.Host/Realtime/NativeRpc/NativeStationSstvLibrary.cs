using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

[Authorize(Roles = "Operator,Administrator")]
public sealed class NativeStationSstvLibrary(StationDeviceBridge bridge) : StationSstvLibrary.StationSstvLibraryBase
{
    private StationSstvLibrary.StationSstvLibraryClient Client => new(bridge.NativeChannel);
    public override Task<SstvLibraryList> List(SstvLibraryQuery request, ServerCallContext context) =>
        Client.ListAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;
    public override Task<SstvLibraryStored> Get(SstvLibraryKey request, ServerCallContext context) =>
        Client.GetAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;
    public override Task<SstvLibraryEntry> Save(SstvLibraryUpload request, ServerCallContext context) =>
        Client.SaveAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;
    public override Task<SstvLibraryEntry> Delete(SstvLibraryKey request, ServerCallContext context) =>
        Client.DeleteAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;
}
