using System.Net;
using System.Net.Http.Json;
using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;

internal static class LogbookMutationChecks
{
    internal static async Task RunAsync(string pipe, HttpClient admin)
    {
        using var client = new StationIpcClient(pipe);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        string folder = Path.Combine(Path.GetTempPath(), "skyroof-edit-" + Guid.NewGuid().ToString("N"));
        try
        {
            var original = await client.SaveQsoAsync(new QsoRecord
            { Id = Guid.NewGuid().ToString("N"), Call = "K9EDIT", StationCall = "K1ABC", Mode = "CW", Band = "40m",
              UtcMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, ct);
            var identity = await client.SyncQsoAsync(new(), ct);
            var backup = new LogbookBackup(folder, identity.DatabaseId);
            await backup.SynchronizeAsync(client, null, ct);
            var edited = original.Clone();
            edited.Notes = "corrected";
            edited.ExtraAdifFields["QSL_SENT"] = "Y";
            var request = new QsoMutationRequest { Expected = original, Replacement = edited };
            await client.MutateQsoAsync(request, ct);
            await client.MutateQsoAsync(request, ct);
            var conflict = original.Clone(); conflict.Notes = "stale";
            try
            {
                await client.MutateQsoAsync(new() { Expected = original, Replacement = conflict }, ct);
                throw new InvalidDataException("Stale update accepted.");
            }
            catch (RpcException e) when (e.StatusCode == StatusCode.FailedPrecondition) { }
            await backup.SynchronizeAsync(client, null, ct);
            if (!backup.Search(new QsoSearch { Call = "K9EDIT" }).Records.Single().Equals(edited))
                throw new InvalidDataException("Replica did not apply edit.");
            using var deleted = await admin.PostAsJsonAsync("/api/v1/station/logbook/mutate",
                new { expected = new { id = edited.Id, utcMilliseconds = edited.UtcMilliseconds.ToString(),
                    call = edited.Call, stationCall = edited.StationCall, mode = edited.Mode, band = edited.Band,
                    notes = edited.Notes, extraAdifFields = new Dictionary<string,string> { ["QSL_SENT"] = "Y" } }, delete = true }, ct);
            deleted.EnsureSuccessStatusCode();
            await backup.SynchronizeAsync(client, null, ct);
            if (backup.Search(new QsoSearch { Call = "K9EDIT" }).Records.Count != 0 ||
                (await client.SearchQsoAsync(new QsoSearch { Call = "K9EDIT" }, ct)).Records.Count != 0)
                throw new InvalidDataException("Deleted QSO still visible.");
            try { await client.SaveQsoAsync(edited, ct); throw new InvalidDataException("Deleted ID resurrected."); }
            catch (RpcException e) when (e.StatusCode == StatusCode.AlreadyExists) { }
            Console.WriteLine("PASS: optimistic QSO edit, QSL field, stale conflict, Web delete and replica tombstone.");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
