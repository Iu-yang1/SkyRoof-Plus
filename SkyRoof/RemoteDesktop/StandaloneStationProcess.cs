using System.Diagnostics;
using System.IO.Pipes;
using Serilog;

namespace SkyRoof.RemoteDesktop;

// Foreground local Station: same typed client as ServerWorkspace, with
// a private configuration and a supervisor whose lifetime follows this UI.
internal sealed class StandaloneStationProcess : IDisposable
{
    private readonly EventWaitHandle stop;
    private readonly Process process;
    private StandaloneStationProcess(EventWaitHandle stop, Process process)
    {
        this.stop = stop;
        this.process = process;
    }

    internal static StandaloneStationProcess Start(DesktopStationSettings profile)
    {
        string config = Path.GetFullPath(profile.ConfigurationFile);
        var document = StationConfigurationFile.Parse(File.ReadAllText(config));
        var environment = StationConfigurationFields.ReadEnvironment(document, "Station");
        if (environment["SKYROOF_STATION_PIPE"]?.GetValue<string>() != profile.StationPipe ||
            environment["SKYROOF_STATION_ID"]?.GetValue<string>() != profile.StationId)
            throw new InvalidDataException("Local configuration station ID/pipe does not match the startup profile.");
        var processes = document["Processes"]?.AsArray() ?? throw new InvalidDataException("Missing local processes.");
        var device = processes.SingleOrDefault(p => p?["Name"]?.GetValue<string>() == "Device");
        string deviceDir = device?["WorkingDirectory"]?.GetValue<string>()
            ?? throw new InvalidDataException("Missing Device working directory.");
        string root = Path.GetDirectoryName(Path.GetFullPath(deviceDir))
            ?? throw new InvalidDataException("Cannot locate Station package.");
        string executable = Path.Combine(root, "Supervisor", "SkyRoof.Remote.Supervisor.exe");
        if (!File.Exists(executable)) throw new FileNotFoundException("Install or extract the matching Station package.", executable);
        VerifyNoStationListener(profile.StationPipe);
        // The foreground supervisor is deliberately local-only. Host-dependent
        // facilities remain available in ServerWorkspace/RemoteClient modes.
        var name = @"Local\SkyRoof-Standalone-Stop-" + Guid.NewGuid().ToString("N");
        var signal = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        try
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false,
                CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable) ?? root };
            start.ArgumentList.Add("--config");
            start.ArgumentList.Add(config);
            start.ArgumentList.Add("--foreground-parent");
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("--foreground-stop-event");
            start.ArgumentList.Add(name);
            var child = Process.Start(start) ?? throw new IOException("Unable to start local Station supervisor.");
            return new(signal, child);
        }
        catch { signal.Dispose(); throw; }
    }

    private static void VerifyNoStationListener(string pipe)
    {
        using var probe = new NamedPipeClientStream(".", pipe, PipeDirection.InOut);
        try { probe.Connect(200); }
        catch (TimeoutException) { return; }
        throw new InvalidOperationException("A Station already owns this IPC endpoint. Stop the existing service or use Server Workspace.");
    }

    public void Dispose()
    {
        stop.Set();
        try
        {
            if (!process.WaitForExit(60000))
                Log.Warning("Local supervisor shutdown timed out; stop requested, check Device PTT/rotator feedback.");
        }
        finally { process.Dispose(); stop.Dispose(); }
    }
}
