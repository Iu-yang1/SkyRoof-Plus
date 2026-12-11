using System.Diagnostics;

namespace SkyRoof.Remote.Supervisor;

public sealed class ManagedProcessSpec
{
    public string Name { get; set; } = "";
    public string Executable { get; set; } = "";
    public string[] Arguments { get; set; } = [];
    public string? WorkingDirectory { get; set; }
    public Dictionary<string, string> Environment { get; set; } = [];
}

public sealed partial class ManagedProcessSupervisor(
    IConfiguration configuration,
    ILogger<ManagedProcessSupervisor> logger) : BackgroundService
{
    private sealed class Child(ManagedProcessSpec spec)
    {
        public ManagedProcessSpec Spec { get; } = spec;
        public Process? Process { get; set; }
        public WindowsChildJob? Job { get; set; }
        public int FailureCount { get; set; }
        public int? LastExitCode { get; set; }
        public DateTimeOffset NextStart { get; set; } = DateTimeOffset.MinValue;
    }

    private FileStream? AcquireConfigurationOwner()
    {
        var path = configuration["ManagedConfigurationPath"];
        if (string.IsNullOrWhiteSpace(path)) return null;
        // Held by both service and foreground runtime: a single configuration
        // cannot launch two independent Device owners.
        return new FileStream(path + ".runtime.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var specs = configuration.GetSection("Processes").Get<ManagedProcessSpec[]>()
            ?? [];
        bool foreground = configuration["foreground-parent"] is not null;
        if (foreground)
            specs = specs.Where(spec => spec.Name != "Host").ToArray();
        using var owner = AcquireConfigurationOwner();
        if (specs.Length == 0)
            throw new InvalidOperationException("Supervisor configuration has no managed processes.");
        var children = specs.Select(spec => new Child(spec)).ToArray();
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            while (!stoppingToken.IsCancellationRequested)
            {
                foreach (var child in children)
                {
                    if (stoppingToken.IsCancellationRequested) break;
                    MaintainChild(child, stoppingToken);
                }
                WriteDiagnostics(children);
                await timer.WaitForNextTickAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            try
            {
                await ShutdownChildrenAsync(children, logger);
            }
            finally
            {
                foreach (var child in children)
                {
                    child.Job?.Dispose();
                    child.Job = null;
                }
                WriteDiagnostics(children, stopped: true);
            }
        }
    }
}
