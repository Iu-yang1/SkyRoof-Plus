using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class StationLogbookService
{
    public override Task<ExternalBatchResult> ReconcileBatch(ExternalBatchRequest request, ServerCallContext context) =>
        RunReconcileBatchAsync(request, context.CancellationToken);

    internal async Task<ExternalBatchResult> RunReconcileBatchAsync(ExternalBatchRequest request, CancellationToken token)
    {
        var settings = WavelogSettings.LoadAll().SingleOrDefault(p => p.Profile == request.ProfileId)
            ?? throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown Wavelog profile."));
        await externalGate.WaitAsync(token);
        try
        {
            StationLogbookStore current;
            lock (gate) current = Store;
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
            var reconciler = new WavelogReconciler(current, settings, new WavelogProtocol(http, settings));
            string key = settings.Peer + (request.Preview ? ":preview-history" : ":merge-history");
            long cursor = current.ExternalCursor(key);
            int limit = Math.Clamp(request.Limit == 0 ? 10 : request.Limit, 1, 30);
            var page = current.ReconcilePage(settings.Peer, cursor, limit + 1);
            var result = new ExternalBatchResult { HasMore = page.Count > limit };
            foreach (var row in page.Take(limit))
            {
                token.ThrowIfCancellationRequested();
                var item = new ExternalBatchEntry { LocalId = row.Id };
                try
                {
                    var snapshot = current.ReadSnapshot(row.Id);
                    // Never send a deletion from automatic/history merge. A
                    // single-record operator action may resolve a tombstone.
                    string resolution = request.Preview || snapshot.Deleted ? "preview" : "merge";
                    item.Reconciliation = await reconciler.RunAsync(new ExternalReconcileRequest
                    { ProfileId = settings.Profile, LocalId = row.Id }, resolution, token);
                }
                catch (Exception e) when (!token.IsCancellationRequested && e is RpcException or InvalidDataException or HttpRequestException or System.Text.Json.JsonException or FormatException or KeyNotFoundException or InvalidOperationException or OperationCanceledException)
                { item.Error = e is InvalidDataException or RpcException ? e.Message : "Remote history record unavailable; retry next cycle."; }
                result.Entries.Add(item);
                result.Cursor = row.Revision;
                current.SaveReconcileCursor(key, row.Revision);
            }
            if (!result.HasMore) current.SaveReconcileCursor(key, 0);
            return result;
        }
        finally { externalGate.Release(); }
    }
}
