using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;

internal static class LogbookBackupChecks
{
    internal static async Task RunAsync(StationIpcClient client, QsoSyncResult first, QsoSyncResult second, CancellationToken token)
    {
        string folder = Path.Combine(Path.GetTempPath(), "skyroof-log-replica-" + Guid.NewGuid().ToString("N"));
        try
        {
            var replica = new LogbookBackup(folder, first.DatabaseId);
            replica.CommitPage(0, first);
            var reopened = LogbookBackup.OpenExisting(replica.FilePath);
            if (reopened.Revision != first.NextRevision) throw new InvalidDataException("Backup checkpoint not durable.");
            var broken = second.Clone();
            broken.NextRevision++;
            try { reopened.CommitPage(first.NextRevision, broken); throw new InvalidOperationException("Invalid page accepted."); }
            catch (InvalidDataException error) when (error.Message == "Invalid logbook sync checkpoint.")
            { Console.WriteLine("PASS: invalid checkpoint rejected."); }
            if (reopened.Revision != first.NextRevision || reopened.Search(new()).Records.Count != 1)
                throw new InvalidDataException("Failed backup page was not rolled back.");
            long revision = await reopened.SynchronizeAsync(client, null, token);
            var records = reopened.Search(new QsoSearch { Limit = 1 });
            if (revision != second.NextRevision || records.Records.Count != 1 || records.NextBeforeId.Length == 0 ||
                reopened.Search(new QsoSearch { BeforeId = records.NextBeforeId }).Records.Count != 1)
                throw new InvalidDataException("Backup resume or pagination mismatch.");
            if (await reopened.SynchronizeAsync(client, null, token) != revision)
                throw new InvalidDataException("Backup replay advanced checkpoint.");
            Console.WriteLine("PASS: local SQLite replica atomic page, failed transaction rollback, restart/resume and pagination.");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
