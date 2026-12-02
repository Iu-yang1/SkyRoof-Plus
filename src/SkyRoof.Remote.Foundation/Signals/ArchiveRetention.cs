using System.Globalization;

namespace SkyRoof.Remote.Foundation.Signals;

// A zero or missing policy never deletes data. Invalid manually edited policies
// are reported and treated as disabled, not as an aggressive fallback.
public static class ArchiveRetention
{
    public static DateTime? Cutoff(string? days, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(days) || days == "0") return null;
        if (!int.TryParse(days, NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count < 1 ||
            count > (utcNow - DateTime.MinValue).TotalDays)
            throw new InvalidDataException("Retention days must be a non-negative integer within the UTC calendar.");
        return utcNow.AddDays(-count);
    }

    public static bool RegularDirectory(string path) => Directory.Exists(path) &&
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    public static bool OldRegularFile(string path, DateTime cutoff)
    {
        var info = new FileInfo(path);
        return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0 &&
            info.LastWriteTimeUtc < cutoff;
    }

    public static void TryRun(string variable, Action<DateTime> prune, Action<string> report)
    {
        try
        {
            if (Cutoff(Environment.GetEnvironmentVariable(variable), DateTime.UtcNow) is { } cutoff)
                prune(cutoff);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { report(variable + ": " + error.Message); }
    }
}
