using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationLogbook(StationDeviceBridge bridge) : StationLogbook.StationLogbookBase
{
    private StationLogbook.StationLogbookClient Client => new(bridge.NativeChannel);
    [Authorize(Roles = "Operator,Administrator")]
    public override Task<ExternalBatchResult> ReconcileBatch(ExternalBatchRequest request, ServerCallContext context) =>
        Client.ReconcileBatchAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;
    [Authorize(Roles = "Operator,Administrator")]
    public override Task<ExternalReconcileResult> ReconcileExternal(ExternalReconcileRequest request, ServerCallContext context) =>
        Client.ReconcileExternalAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;
    [Authorize(Roles = "Operator,Administrator")]
    public override Task<QsoMutationResult> Mutate(QsoMutationRequest request, ServerCallContext context) =>
        Client.MutateAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;
    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<QsoRecord> Save(QsoRecord request, ServerCallContext context)
    {
        using var call = Client.SaveAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<QsoSearchResult> Search(QsoSearch request, ServerCallContext context)
    {
        using var call = Client.SearchAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<QsoAdif> Export(QsoSearch request, ServerCallContext context)
    {
        using var call = Client.ExportAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<QsoImportResult> ImportAdif(QsoImportRequest request, ServerCallContext context) =>
        Client.ImportAdifAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<ExternalLogSyncResult> SyncExternal(ExternalLogSyncRequest request, ServerCallContext context) =>
        Client.SyncExternalAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    public override Task<QsoSyncResult> Sync(QsoSyncRequest request, ServerCallContext context) =>
        Client.SyncAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;
}
