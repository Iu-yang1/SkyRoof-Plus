using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal static class StationStorageDiagnostics
{
    internal static IEnumerable<StationComponentDiagnostic> Read()
    {
        yield return Volume("Recording storage", StationRecordingFiles.DirectoryPath, "SKYROOF_RECORDING_RETENTION_DAYS");
        yield return Volume("Auto QSO storage", AutoQsoJournal.Root, "SKYROOF_AUTO_QSO_RETENTION_DAYS");
        string telemetry = Environment.GetEnvironmentVariable("SKYROOF_TELEMETRY_ARCHIVE_DIRECTORY") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyRoof", "Remote", "TelemetryDecodes", "Binary");
        yield return Volume("Telemetry storage", telemetry, null);
    }

    private static StationComponentDiagnostic Volume(string name, string path, string? variable)
    {
        var row = new StationComponentDiagnostic { Name = name, State = "available" };
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path)) ?? path);
            string policy = variable is null ? "" : "; retention days=" + (Environment.GetEnvironmentVariable(variable) ?? "0");
            row.Detail = $"Free bytes={drive.AvailableFreeSpace}; volume bytes={drive.TotalSize}" + policy;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { row.State = "unavailable"; row.Detail = error.GetType().Name; }
        return row;
    }
}
