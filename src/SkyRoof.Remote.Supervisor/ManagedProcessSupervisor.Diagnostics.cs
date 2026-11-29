using System.Text.Json;

namespace SkyRoof.Remote.Supervisor;

public sealed partial class ManagedProcessSupervisor
{
    private DateTimeOffset nextDiagnosticWrite;

    private void WriteDiagnostics(Child[] children, bool stopped = false)
    {
        var path = configuration["DiagnosticsFile"];
        var now = DateTimeOffset.UtcNow;
        if (string.IsNullOrWhiteSpace(path) || (!stopped && now < nextDiagnosticWrite)) return;
        nextDiagnosticWrite = now.AddSeconds(1);
        string? temporary = null;
        try
        {
            path = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
            temporary = path + ".part";
            var processes = children.Select(child =>
            {
                var running = !stopped && child.Process is { HasExited: false };
                return new
                {
                    name = child.Spec.Name,
                    state = stopped ? "stopped" : running ? "running" : "backoff",
                    pid = running ? child.Process?.Id ?? 0 : 0,
                    failureCount = child.FailureCount,
                    lastExitCode = child.LastExitCode,
                    nextStartUtc = child.NextStart
                };
            }).ToArray();
            File.WriteAllText(temporary, JsonSerializer.Serialize(new
            {
                utcMs = now.ToUnixTimeMilliseconds(),
                supervisorPid = Environment.ProcessId,
                processes
            }));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Cannot publish supervisor diagnostics.");
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { logger.LogWarning(ex, "Cannot remove supervisor diagnostics temporary file."); }
            }
        }
    }
}
