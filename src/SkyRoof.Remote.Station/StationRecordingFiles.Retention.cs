using SkyRoof.Remote.Foundation.Signals;

namespace SkyRoof.Remote.Station;

internal static partial class StationRecordingFiles
{
    // Called while the recorder is not running; preserve all segments of
    // a durable intent so restart accounting remains correct.
    internal static void Prune(DateTime cutoff, string? retainedId, ILogger logger)
    {
        if (!ArchiveRetention.RegularDirectory(DirectoryPath)) return;
        foreach (var path in Directory.EnumerateFiles(DirectoryPath, "skyroof-*.wav"))
        {
            try
            {
                if (!IsStationFile(path) || !ArchiveRetention.OldRegularFile(path, cutoff) ||
                    (retainedId is not null && Path.GetFileName(path).Contains("-" + retainedId, StringComparison.Ordinal))) continue;
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                    if (!IsFinalized(input)) continue;
                File.Delete(path);
                logger.LogInformation("Expired Station recording {File}", Path.GetFileName(path));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { logger.LogWarning(error, "Cannot remove expired recording {File}", Path.GetFileName(path)); }
        }
    }
}
