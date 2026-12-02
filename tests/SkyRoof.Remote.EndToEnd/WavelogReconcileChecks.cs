using System.Net.Http.Json;
using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;

internal static class WavelogReconcileChecks
{
    internal static async Task RunAsync(string pipe, HttpClient admin, WavelogFixture remote)
    {
        using var client = new StationIpcClient(pipe);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        async Task<QsoRecord> Read() => (await client.SearchQsoAsync(new QsoSearch { Call = "K2NEW" }, ct)).Records.Single();
        var original = await Read();
        var request = new ExternalReconcileRequest { LocalId = original.Id, ProfileId = 1, Resolution = "merge" };
        var linked = await client.ReconcileExternalAsync(request, ct);
        if (linked.RemoteId != 2 || linked.State != "synchronized") throw new InvalidDataException("Initial Wavelog binding failed.");
        var edited = original.Clone(); edited.Notes = "local note"; edited.ExtraAdifFields["QSL_SENT"] = "Y";
        await client.MutateQsoAsync(new() { Expected = original, Replacement = edited }, ct);
        remote.SetRemoteReport("-12");
        var merged = await client.ReconcileExternalAsync(request, ct);
        var current = await Read();
        if (merged.State != "synchronized" || current.Received != "-12" || remote.RemoteComment != "local note" || remote.RemoteQslSent != "Y")
            throw new InvalidDataException("Disjoint Wavelog edits did not merge.");
        var conflict = current.Clone(); conflict.Notes = "operator note";
        await client.MutateQsoAsync(new() { Expected = current, Replacement = conflict }, ct);
        remote.SetRemoteComment("remote note");
        var pending = await client.ReconcileExternalAsync(request, ct);
        if (pending.State != "conflict" || !pending.Differences.Any(d => d.Field == "comment" && d.Conflict) ||
            (await Read()).Notes != "operator note" || remote.RemoteComment != "remote note")
            throw new InvalidDataException("Wavelog concurrent conflict was not retained.");
        using var resolved = await admin.PostAsJsonAsync("/api/v1/station/logbook/reconcile",
            new { profileId = 1, localId = original.Id, remoteId = "2", resolution = "local" }, ct);
        resolved.EnsureSuccessStatusCode();
        if (remote.RemoteComment != "operator note") throw new InvalidDataException("Web conflict resolution did not update Wavelog.");
        var page = await client.ReconcileBatchAsync(new ExternalBatchRequest { ProfileId = 1, Limit = 30, Preview = true }, ct);
        if (!page.Entries.Any(e => e.LocalId == original.Id && e.Reconciliation?.State == "equal") || page.HasMore)
            throw new InvalidDataException("History preview did not include linked contact.");
        await client.MutateQsoAsync(new() { Expected = await Read(), Delete = true }, ct);
        var deleted = await client.ReconcileExternalAsync(request, ct);
        if (deleted.State != "remote-deleted" || !remote.RemoteDeleted) throw new InvalidDataException("Wavelog delete was not confirmed.");
        Console.WriteLine("PASS: Wavelog stable-ID binding, disjoint merge, QSL, conflicts, Web resolution and deletion.");
    }
}
