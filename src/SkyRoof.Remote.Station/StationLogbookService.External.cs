using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class StationLogbookService
{
    private readonly SemaphoreSlim externalGate = new(1, 1);

    public override Task<ExternalLogSyncResult> SyncExternal(ExternalLogSyncRequest request, ServerCallContext context) =>
        RunExternalAsync(context.CancellationToken, request.Provider);

    internal async Task<ExternalLogSyncResult> RunExternalAsync(CancellationToken token, string provider = "")
    {
        var profiles = provider switch
        {
            "" or "wavelog" => WavelogSettings.LoadAll(),
            "qrz" => WavelogSettings.LoadQrz(),
            _ => throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown external log provider."))
        };
        await externalGate.WaitAsync(token);
        try
        {
            StationLogbookStore current;
            lock (gate) current = Store;
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
            var aggregate = new ExternalLogSyncResult();
            foreach (var settings in profiles)
            {
                IExternalLogProvider adapter = settings.Provider == "qrz" ?
                    new QrzLogbookProtocol(http, settings) : new WavelogProtocol(http, settings);
                var result = await SyncProviderAsync(current, settings, adapter, token);
                aggregate.Pulled += result.Pulled;
                aggregate.Pushed += result.Pushed;
                aggregate.Matched += result.Matched;
                aggregate.Skipped += result.Skipped;
                aggregate.HasMore |= result.HasMore;
                aggregate.Profiles.Add(new ExternalProfileSyncResult
                {
                    ProfileId = settings.Profile, StationCall = settings.Call, Grid = settings.Grid,
                    RemoteCursor = result.RemoteCursor, LocalRevision = result.LocalRevision, HasMore = result.HasMore
                });
                if (profiles.Count == 1)
                { aggregate.RemoteCursor = result.RemoteCursor; aggregate.LocalRevision = result.LocalRevision; }
            }
            return aggregate;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new RpcException(new Status(StatusCode.Unavailable, "External log request timed out; retry from saved cursors.")); }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException or
            KeyNotFoundException or InvalidDataException or InvalidOperationException)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition,
                error is InvalidDataException ? error.Message : "External log response or connection failed; retry from saved cursors."));
        }
        finally { externalGate.Release(); }
    }

    private static async Task<ExternalLogSyncResult> SyncProviderAsync(StationLogbookStore store,
        WavelogSettings settings, IExternalLogProvider protocol, CancellationToken token)
    {
        string peer = settings.Peer;
        var result = new ExternalLogSyncResult
        {
            RemoteCursor = store.ExternalCursor(peer + ":pull"),
            LocalRevision = store.ExternalCursor(peer + ":push")
        };
        var pull = await protocol.PullAsync(result.RemoteCursor, token);
        if (pull.Records.Count > 0)
        {
            var counts = store.CommitExternalPull(settings, pull, token);
            result.Pulled = counts.Added;
            result.Matched = counts.Matched;
            result.RemoteCursor = pull.Cursor;
        }
        if (pull.More) { result.HasMore = true; return result; }

        var identity = store.Sync(new QsoSyncRequest { Limit = 1 }).DatabaseId;
        var page = store.Sync(new QsoSyncRequest { DatabaseId = identity, AfterRevision = result.LocalRevision, Limit = 20 }, additionsOnly: true);
        foreach (var entry in page.Entries)
        {
            token.ThrowIfCancellationRequested();
            bool eligible = settings.Matches(entry.Record);
            if (eligible && !store.ExternalDelivered(peer, entry.Record.Id))
            {
                if (await protocol.PushAsync(entry.Record, token)) result.Pushed++;
                else result.Skipped++;
            }
            else result.Skipped++;
            store.CommitExternalPush(peer, entry, eligible);
            result.LocalRevision = entry.Revision;
        }
        result.HasMore = page.HasMore;
        return result;
    }
}
