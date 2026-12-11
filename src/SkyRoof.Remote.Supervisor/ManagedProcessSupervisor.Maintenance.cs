using System.ComponentModel;

namespace SkyRoof.Remote.Supervisor;

public sealed partial class ManagedProcessSupervisor
{
    private void MaintainChild(Child child, CancellationToken stoppingToken)
    {
        var process = child.Process;
        if (process is { HasExited: false }) return;
        if (process is not null)
        {
            logger.LogWarning("Child {Child} exited with code {Code}.",
                child.Spec.Name, process.ExitCode);
            child.LastExitCode = process.ExitCode;
            child.Job?.Dispose();
            child.Job = null;
            process.Dispose();
            child.Process = null;
            child.FailureCount++;
            var wait = Math.Min(30, 1 << Math.Min(5, child.FailureCount - 1));
            child.NextStart = DateTimeOffset.UtcNow.AddSeconds(wait);
        }
        if (stoppingToken.IsCancellationRequested) return;
        if (DateTimeOffset.UtcNow < child.NextStart) return;
        try
        {
            child.Process = Launch(child);
            logger.LogInformation("Started child {Child}, PID {Pid}.",
                child.Spec.Name, child.Process.Id);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException
            or InvalidOperationException)
        {
            child.FailureCount++;
            var delay = Math.Min(30, 1 << Math.Min(5, child.FailureCount - 1));
            child.NextStart = DateTimeOffset.UtcNow.AddSeconds(delay);
            logger.LogError(ex,
                "Child {Child} launch failed; retry in {Delay}s. Other services remain running.",
                child.Spec.Name, delay);
        }
    }
}
