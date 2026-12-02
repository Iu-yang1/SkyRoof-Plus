using System.Diagnostics;

namespace SkyRoof.Remote.Supervisor;

internal sealed class ForegroundLifetime(IConfiguration configuration, IHostApplicationLifetime lifetime, ILogger<ForegroundLifetime> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!int.TryParse(configuration["foreground-parent"], out int pid) || pid <= 0)
            throw new InvalidOperationException("Foreground Station requires its desktop parent PID.");
        string eventName = configuration["foreground-stop-event"]
            ?? throw new InvalidOperationException("Foreground Station requires its desktop shutdown event.");
        using var stop = EventWaitHandle.OpenExisting(eventName);
        try
        {
            using var parent = Process.GetProcessById(pid);
            while (!stoppingToken.IsCancellationRequested && !stop.WaitOne(0) && !parent.HasExited)
                await Task.Delay(200, stoppingToken);
        }
        catch (ArgumentException error) { logger.LogInformation(error, "Desktop parent exited before foreground supervisor attached."); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { logger.LogDebug("Foreground supervisor cancellation requested."); }
        finally { lifetime.StopApplication(); }
    }
}
