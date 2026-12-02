using System.Globalization;
using System.Text.RegularExpressions;

namespace SkyRoof.Remote.Foundation.Signals;

// Run before the DSP starts its archive writer. Only recognized complete
// frame pairs and final products qualify; partial images and foreign files stay.
public static partial class TelemetryArchiveRetention
{
    [GeneratedRegex(@"\A[0-9]{8}_[0-9]{6}_[0-9]{3}_[0-9]{8,19}(?:_[0-9a-f]{8})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex FrameStem();

    public static void Prune(string root, DateTime cutoff, Action<string> report)
    {
        if (!ArchiveRetention.RegularDirectory(root)) return;
        foreach (var norad in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(norad);
            if (!ArchiveRetention.RegularDirectory(norad) ||
                (name != "Unknown" && !int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out _))) continue;
            foreach (var day in DayFolders(norad))
                foreach (var log in Directory.EnumerateFiles(day, "*.log"))
                    RemoveFrame(log, cutoff, report);
        }
        var products = Path.Combine(root, "_products");
        var catalog = Path.Combine(products, "catalog");
        if (!ArchiveRetention.RegularDirectory(products) || !ArchiveRetention.RegularDirectory(catalog)) return;
        foreach (var norad in Directory.EnumerateDirectories(catalog).Where(ArchiveRetention.RegularDirectory))
            foreach (var day in DayFolders(norad))
                foreach (var meta in Directory.EnumerateFiles(day, "*.json"))
                    RemoveProduct(root, meta, cutoff, report);
    }

    private static IEnumerable<string> DayFolders(string root) =>
        Directory.EnumerateDirectories(root).Where(path => ArchiveRetention.RegularDirectory(path) &&
            DateOnly.TryParseExact(Path.GetFileName(path), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _));

    private static void RemoveFrame(string log, DateTime cutoff, Action<string> report)
    {
        var stem = Path.GetFileNameWithoutExtension(log);
        if (!FrameStem().IsMatch(stem) || !stem.StartsWith(Path.GetFileName(Path.GetDirectoryName(log)) + "_", StringComparison.Ordinal)) return;
        RemovePair(Path.ChangeExtension(log, ".bin"), log, cutoff, report);
    }

    private static void RemoveProduct(string root, string metadata, DateTime cutoff, Action<string> report)
    {
        if (!ArchiveRetention.OldRegularFile(metadata, cutoff)) return;
        var record = TelemetryProductStore.Read(metadata);
        if (record is null || !record.Final || record.UpdatedUtc.UtcDateTime >= cutoff ||
            record.Id == Guid.Empty || record.Norad <= 0 || !TelemetryProductStore.ValidFormat(record.Format) ||
            Path.GetFileNameWithoutExtension(metadata) != TelemetryProductStore.Cursor(record) ||
            Path.GetFullPath(Path.GetDirectoryName(metadata) ?? "") != Path.GetFullPath(TelemetryProductStore.CatalogPath(root,
                record.Norad, record.Utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture)))) return;
        var product = TelemetryProductStore.ProductPath(root, record.Id, record.Format);
        if (File.Exists(product) && new FileInfo(product).Length == record.Bytes)
            RemovePair(product, metadata, cutoff, report);
    }

    private static void RemovePair(string payload, string metadata, DateTime cutoff, Action<string> report)
    {
        try
        {
            if (!ArchiveRetention.OldRegularFile(payload, cutoff) || !ArchiveRetention.OldRegularFile(metadata, cutoff)) return;
            File.Delete(payload);
            File.Delete(metadata);
            report("Expired archive: " + Path.GetFileName(metadata));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { report("Archive retained or partially removed: " + Path.GetFileName(metadata) + ": " + error.Message); }
    }
}
