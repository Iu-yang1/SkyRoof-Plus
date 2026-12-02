using SkyRoof.Remote.Foundation.Signals;

internal static class ArchiveRetentionTests
{
    internal static void Run()
    {
        var now = DateTime.UtcNow;
        if (ArchiveRetention.Cutoff(null, now) is not null || ArchiveRetention.Cutoff("0", now) is not null)
            throw new InvalidOperationException("Default retention is destructive.");
        var cutoff = ArchiveRetention.Cutoff("30", now) ?? throw new InvalidOperationException();
        string root = Path.Combine(Path.GetTempPath(), "skyroof-retention-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var old = new DateTimeOffset(now.AddDays(-60));
            var final = new TelemetryProductRecord(Guid.NewGuid(), "txt", "final", 1, 1, true, true, 1,
                old, old, 123, "fixture", "fixture", 3);
            var partial = final with { Id = Guid.NewGuid(), Final = false };
            TelemetryProductStore.Save(root, final, new byte[3]);
            TelemetryProductStore.Save(root, partial, new byte[3]);
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetLastWriteTimeUtc(file, old.UtcDateTime);
            string foreign = Path.Combine(root, "manual.txt");
            File.WriteAllText(foreign, "keep");
            TelemetryArchiveRetention.Prune(root, cutoff, _ => { });
            if (File.Exists(TelemetryProductStore.ProductPath(root, final.Id, final.Format)) ||
                !File.Exists(TelemetryProductStore.ProductPath(root, partial.Id, partial.Format)) || !File.Exists(foreign))
                throw new InvalidOperationException("Retention removed a partial/foreign product or retained expired final data.");
        }
        finally { Directory.Delete(root, true); }
    }
}
