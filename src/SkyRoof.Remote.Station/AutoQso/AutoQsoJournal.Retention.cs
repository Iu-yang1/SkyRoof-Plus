using SkyRoof.Remote.Foundation.Signals;

namespace SkyRoof.Remote.Station;

internal static partial class AutoQsoJournal
{
    // Run after recovery and before the RPC listener serves requests.
    // Never recurse into foreign directories or remove an incomplete job.
    internal static void Prune(DateTime cutoff, ILogger logger)
    {
        if (!ArchiveRetention.RegularDirectory(Root)) return;
        foreach (var folder in Directory.EnumerateDirectories(Root))
        {
            string id = Path.GetFileName(folder);
            if (!Guid.TryParseExact(id, "N", out _) || !ArchiveRetention.RegularDirectory(folder)) continue;
            try
            {
                string statusPath = Path.Combine(folder, "status.pb");
                if (!ArchiveRetention.OldRegularFile(statusPath, cutoff)) continue;
                var status = ReadStatus(id);
                if (status.Running || status.JobId != id || status.LastSequence <= 0 ||
                    status.State is not ("completed" or "attempts-exhausted" or "error" or "cancelled" or "interrupted")) continue;
                if (Directory.EnumerateDirectories(folder).Any()) continue;
                var entries = Directory.GetFiles(folder);
                if (entries.LongLength - 1 != status.LastSequence ||
                    entries.Any(path => !ArchiveRetention.OldRegularFile(path, cutoff))) continue;
                if (!Enumerable.Range(1, entries.Length - 1).All(i => File.Exists(Path.Combine(folder, $"event-{i:D20}.pb")))) continue;
                var expired = folder + ".expired-" + Guid.NewGuid().ToString("N");
                Directory.Move(folder, expired);
                Directory.Delete(expired, recursive: true);
                logger.LogInformation("Expired automatic QSO journal {JobId}", id);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Google.Protobuf.InvalidProtocolBufferException)
            { logger.LogWarning(error, "Cannot prune automatic QSO journal {JobId}", id); }
        }
    }
}
