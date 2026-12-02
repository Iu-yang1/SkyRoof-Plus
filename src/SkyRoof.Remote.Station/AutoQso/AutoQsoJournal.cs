using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal static partial class AutoQsoJournal
{
    internal static string Root => Environment.GetEnvironmentVariable("SKYROOF_AUTO_QSO_DIRECTORY") ??
        (Environment.GetEnvironmentVariable("SKYROOF_TRACKING_JOB_FILE") ??
            Path.Combine(AppContext.BaseDirectory, "tracking.json")) + ".auto-qso";

    internal static string DirectoryFor(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid automatic QSO job ID."));
        return Path.Combine(Root, id);
    }

    internal static void SaveStatus(AutoQsoStatus status) =>
        AtomicWrite(Path.Combine(DirectoryFor(status.JobId), "status.pb"), status.ToByteArray());

    internal static AutoQsoStatus ReadStatus(string id)
    {
        var path = Path.Combine(DirectoryFor(id), "status.pb");
        if (!File.Exists(path)) throw new RpcException(new Status(StatusCode.NotFound, "Automatic QSO job not found."));
        return AutoQsoStatus.Parser.ParseFrom(File.ReadAllBytes(path));
    }

    internal static void AddEvent(string id, AutoQsoEvent item)
    {
        AtomicWrite(Path.Combine(DirectoryFor(id), $"event-{item.Sequence:D20}.pb"), item.ToByteArray());
    }

    internal static AutoQsoEvents ReadEvents(AutoQsoStatus status, long after)
    {
        if (after < 0) throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid event cursor."));
        var result = new AutoQsoEvents { Status = status };
        for (long next = after + 1; next <= status.LastSequence && result.Events.Count < 100; next++)
        {
            string path = Path.Combine(DirectoryFor(status.JobId), $"event-{next:D20}.pb");
            result.Events.Add(AutoQsoEvent.Parser.ParseFrom(File.ReadAllBytes(path)));
        }
        return result;
    }

    internal static void Recover(ILogger logger)
    {
        if (!Directory.Exists(Root)) return;
        foreach (string folder in Directory.EnumerateDirectories(Root))
        {
            string id = Path.GetFileName(folder);
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            try
            {
                var state = ReadStatus(id);
                if (!state.Running) continue;
                // If a crash occurred between event and status writes, overwrite only
                // the unpublished next event with a terminal interruption record.
                state.Running = false;
                state.State = "interrupted";
                state.LastSequence++;
                AddEvent(id, new AutoQsoEvent
                {
                    Sequence = state.LastSequence, UtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    State = "interrupted", Json = "{\"state\":\"interrupted\",\"error\":\"Station restarted; no automatic TX replay.\"}"
                });
                SaveStatus(state);
            }
            catch (Exception error) { logger.LogWarning(error, "Cannot recover automatic QSO journal {JobId}", id); }
        }
    }

    private static void AtomicWrite(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new IOException("Missing journal directory."));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
