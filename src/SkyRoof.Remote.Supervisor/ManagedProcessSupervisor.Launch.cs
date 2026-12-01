using System.Diagnostics;

namespace SkyRoof.Remote.Supervisor;

public sealed partial class ManagedProcessSupervisor
{
    private Process Launch(ManagedProcessSpec spec)
    {
        if (string.IsNullOrWhiteSpace(spec.Name) || string.IsNullOrWhiteSpace(spec.Executable))
            throw new InvalidOperationException("Managed process must have a name and executable.");
        var start = new ProcessStartInfo(spec.Executable)
        {
            UseShellExecute = false,
            WorkingDirectory = spec.WorkingDirectory ?? AppContext.BaseDirectory
        };
        foreach (var arg in spec.Arguments)
            start.ArgumentList.Add(arg);
        foreach (var (name, value) in spec.Environment)
            start.Environment[name] = value;
        if (spec.Name == "Host" && configuration["ManagedConfigurationPath"] is { Length: > 0 } path)
            start.Environment["SKYROOF_MANAGED_CONFIG_PATH"] = path;
        return Process.Start(start)
            ?? throw new InvalidOperationException("Cannot start managed process " + spec.Name);
    }
}
