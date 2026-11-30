using System.Text.Json;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed partial class WavelogReconciler(StationLogbookStore store, WavelogSettings settings, WavelogProtocol api)
{
    internal async Task<ExternalReconcileResult> RunAsync(ExternalReconcileRequest request, string resolution, CancellationToken token)
    {
        var snapshot = store.ReadSnapshot(request.LocalId);
        var local = snapshot.Record;
        if (!settings.Matches(local)) throw new InvalidDataException("QSO does not match selected profile.");
        var link = store.ReadLink(settings.Peer, local.Id);
        if (link is not null && request.RemoteId != 0 && request.RemoteId != link.RemoteId)
            throw new InvalidDataException("Existing external ID binding cannot be silently replaced.");
        long id = link?.RemoteId ?? request.RemoteId;
        if (id == 0) id = await api.FindRemoteAsync(local, token);
        if (id == 0) throw new InvalidDataException("No unique remote QSO found. Synchronize new records first or select a remote ID.");
        store.AssertRemoteLinkAvailable(settings.Peer, local.Id, id);
        var remote = await api.ReadRemoteAsync(id, token);
        var result = new ExternalReconcileResult { RemoteId = id, LocalDeleted = snapshot.Deleted, RemoteMissing = remote is null };
        if (remote is null) return HandleMissing(snapshot, link, resolution, result);
        if (remote.Value.GetProperty("station_id").GetInt32() != settings.Profile ||
            (link is null && !WavelogFields.SameContact(local, remote.Value, settings.Profile)))
            throw new InvalidDataException("Remote QSO identity/profile does not match.");
        var fields = WavelogFields.Remote(remote.Value);
        if (snapshot.Deleted) return await HandleDeletedAsync(snapshot, link, fields, resolution, result, token);
        return await MergeAsync(local, remote.Value, fields, link, resolution, result, token);
    }

    private ExternalReconcileResult HandleMissing(LocalQsoSnapshot local, ExternalQsoLink? link,
        string resolution, ExternalReconcileResult result)
    {
        result.State = "remote-missing";
        result.Detail = "HTTP 404 can mean deletion or changed remote access. Inspect the account before resolving.";
        if (link is not null && resolution == "remote" && !local.Deleted)
        {
            store.Mutate(local.Record, null);
            result.LocalDeleted = true;
            result.State = "local-deleted";
            result.Detail = "Operator accepted remote absence; Station tombstone committed.";
        }
        return result;
    }

    private async Task<ExternalReconcileResult> HandleDeletedAsync(LocalQsoSnapshot local, ExternalQsoLink? link,
        Dictionary<string,string> remote, string resolution, ExternalReconcileResult result, CancellationToken token)
    {
        bool unchanged = link is not null && link.Baseline.Count == remote.Count &&
            link.Baseline.All(p => remote.TryGetValue(p.Key, out string? value) && value == p.Value);
        result.State = unchanged ? "delete-pending" : "conflict";
        result.Detail = unchanged ? "Station deletion has not been sent." :
            "Remote record differs from the last common baseline (or has not been linked).";
        if (resolution == "local" || (resolution == "merge" && unchanged))
        {
            await api.DeleteRemoteAsync(result.RemoteId, token);
            store.WriteLink(settings.Peer, local.Record.Id, result.RemoteId, remote);
            result.State = "remote-deleted";
            result.RemoteMissing = true;
            result.Detail = "Wavelog confirmed deletion (HTTP 204).";
        }
        else if (resolution == "remote") result.Detail = "Station tombstone is retained; restoring a deleted QSO requires a new record.";
        return result;
    }
}
