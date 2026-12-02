using System.Text.Json;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed partial class WavelogReconciler
{
    private async Task<ExternalReconcileResult> MergeAsync(QsoRecord local, JsonElement remote,
        ExternalQsoLink? link, string resolution,
        ExternalReconcileResult result, CancellationToken token)
    {
        var fields = WavelogFields.Remote(remote);
        var own = WavelogFields.Local(local);
        var differences = ExternalFieldMerge.Differences(own, fields, link?.Baseline);
        result.Differences.AddRange(differences);
        result.State = differences.Any(p => p.Conflict) ? "conflict" : differences.Count == 0 ? "equal" : "pending";
        result.Detail = "Only fields returned by Wavelog are reconciled; unexposed ADIF fields remain unchanged.";
        if (resolution == "preview" || (resolution == "merge" && differences.Any(p => p.Conflict))) return result;
        if (link is not null && link.Baseline.Keys.Any(key => !fields.ContainsKey(key)))
            throw new InvalidDataException("Previously exposed Wavelog field is now unavailable; baseline retained.");
        var push = new Dictionary<string,string>();
        var pull = new Dictionary<string,string>();
        foreach (var diff in differences)
        {
            bool useLocal = resolution == "local" || (resolution == "merge" &&
                link is not null && link.Baseline.TryGetValue(diff.Field, out string? prior) && diff.RemoteValue == prior);
            if (useLocal) push[diff.Field] = diff.LocalValue;
            else pull[diff.Field] = diff.RemoteValue;
        }
        var replacement = WavelogFields.Apply(local, pull, remote);
        if (push.Count > 0)
        {
            await api.PatchRemoteAsync(result.RemoteId, push, token);
            var readback = await api.ReadRemoteAsync(result.RemoteId, token);
            if (readback is null) throw new InvalidDataException("Remote QSO unavailable after PATCH.");
            var actual = WavelogFields.Remote(readback.Value);
            foreach (var field in fields)
            {
                string expected = push.TryGetValue(field.Key, out string? value) ? value : field.Value;
                if (!actual.TryGetValue(field.Key, out string? read) || read != expected)
                    throw new InvalidDataException("Wavelog readback changed; inspect before retrying reconciliation.");
            }
            fields = actual;
        }
        if (!replacement.Equals(local)) store.Mutate(local, replacement);
        else
        {
            var latest = store.ReadSnapshot(local.Id);
            if (!latest.Record.Equals(local) || latest.Deleted)
                throw new InvalidDataException("Station changed during remote reconciliation; reload.");
        }
        store.WriteLink(settings.Peer, local.Id, result.RemoteId, fields);
        result.State = "synchronized";
        result.Detail = "Common baseline committed; non-exposed fields remain unchanged.";
        return result;
    }
}
