using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient
{
    private StationLogbook.StationLogbookClient Logbook => new(channel);
    public Task<QsoMutationResult> MutateQsoAsync(QsoMutationRequest request, CancellationToken token) =>
        Logbook.MutateAsync(request, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token).ResponseAsync;
    public Task<QsoRecord> SaveQsoAsync(QsoRecord record, CancellationToken token) =>
        Logbook.SaveAsync(record, deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: token).ResponseAsync;
    public Task<QsoSearchResult> SearchQsoAsync(QsoSearch request, CancellationToken token) =>
        Logbook.SearchAsync(request, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token).ResponseAsync;
    public Task<QsoAdif> ExportQsoAsync(QsoSearch request, CancellationToken token) =>
        Logbook.ExportAsync(request, deadline: DateTime.UtcNow.AddSeconds(30), cancellationToken: token).ResponseAsync;
    public Task<QsoImportResult> ImportAdifDocumentAsync(QsoImportRequest request, CancellationToken token) =>
        Logbook.ImportAdifAsync(request, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: token).ResponseAsync;
    public Task<ExternalBatchResult> ReconcileBatchAsync(ExternalBatchRequest request, CancellationToken token) =>
        Logbook.ReconcileBatchAsync(request, deadline: DateTime.UtcNow.AddMinutes(5), cancellationToken: token).ResponseAsync;
    public Task<ExternalReconcileResult> ReconcileExternalAsync(ExternalReconcileRequest request, CancellationToken token) =>
        Logbook.ReconcileExternalAsync(request, deadline: DateTime.UtcNow.AddMinutes(2), cancellationToken: token).ResponseAsync;
    public Task<ExternalLogSyncResult> SyncExternalLogAsync(CancellationToken token, string provider = "") =>
        Logbook.SyncExternalAsync(new ExternalLogSyncRequest { Provider = provider }, deadline: DateTime.UtcNow.AddMinutes(3), cancellationToken: token).ResponseAsync;
    public Task<QsoSyncResult> SyncQsoAsync(QsoSyncRequest request, CancellationToken token) =>
        Logbook.SyncAsync(request, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token).ResponseAsync;
}
