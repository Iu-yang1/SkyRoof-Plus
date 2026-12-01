using System.Text.Json;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

// The immutable claim survives waveform cleanup. A duplicate JobId is
// rejected even after its payload is removed or Device restarts.
internal static class TimedTxHistory
{
    internal static string Root => Environment.GetEnvironmentVariable("SKYROOF_TIMED_TX_DIRECTORY") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SkyRoof", "Remote", "timed-tx");

    internal static void Finish(Guid id, string state, TimedTxReceipt? receipt, ILogger logger)
    {
        string prefix = Path.Combine(Root, id.ToString("N"));
        string path = prefix + ".receipt.json";
        string temporary = path + ".tmp";
        try
        {
            if (!File.Exists(path))
            {
                using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, new
                    {
                        jobId = id, state, utc = DateTimeOffset.UtcNow,
                        actualFirstPacketUtcNanoseconds = receipt?.ActualFirstPacketUtcNanoseconds,
                        sourceSamples = receipt?.SourceSamples,
                        playbackBackend = receipt?.PlaybackBackend,
                        playbackStartedUtcNanoseconds = receipt?.PlaybackStartedUtcNanoseconds
                    });
                    stream.Flush(true);
                }
                File.Move(temporary, path);
            }
            // Only remove a payload after the terminal receipt is durable.
            File.Delete(prefix + ".pcm");
            File.Delete(prefix + ".json");
            foreach (var part in Directory.EnumerateFiles(Root, id.ToString("N") + ".pcm.*.part"))
                File.Delete(part);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { logger.LogWarning(error, "Timed TX history/cleanup failed for {JobId}; retained claim", id); }
    }

    internal static void Recover(ILogger logger)
    {
        if (!Directory.Exists(Root)) return;
        foreach (var claim in Directory.EnumerateFiles(Root, "*.claim"))
        {
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(claim), "N", out var id))
                Finish(id, "legacy-or-interrupted", null, logger);
        }
    }
}
