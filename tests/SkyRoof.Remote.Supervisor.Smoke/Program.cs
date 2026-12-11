using System.Diagnostics;
using System.Text.Json;

if (args is ["child", var marker])
{
    File.AppendAllText(marker, DateTime.UtcNow.Ticks + Environment.NewLine);
    if (ReadStartCount(marker) == 1) Environment.Exit(17);
    await Task.Delay(TimeSpan.FromSeconds(30));
    return;
}

var supervisorDll = Path.GetFullPath(args.Single());
var selfDll = System.Reflection.Assembly.GetExecutingAssembly().Location;
var dir = Path.Combine(Path.GetTempPath(), "skyroof-supervisor-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);
var config = Path.Combine(dir, "supervisor.json");
var markerPath = Path.Combine(dir, "started.txt");
var diagnostics = Path.Combine(dir, "supervisor-status.json");
var data = new
{
    DiagnosticsFile = diagnostics,
    Processes = new[]
    {
        new {
            Name = "unavailable-optional-component",
            Executable = Path.Combine(dir, "missing-optional-service.exe"),
            Arguments = Array.Empty<string>(),
            WorkingDirectory = dir
        },
        new {
            Name = "simulated-device",
            Executable = "dotnet",
            Arguments = new[] { selfDll, "child", markerPath },
            WorkingDirectory = dir
        }
    }
};
File.WriteAllText(config, JsonSerializer.Serialize(data));
var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
start.ArgumentList.Add(supervisorDll);
start.Environment["SKYROOF_SUPERVISOR_CONFIG"] = config;
using var supervisor = Process.Start(start)
    ?? throw new InvalidOperationException("Supervisor did not start.");
Process? ownedChild = null;
try
{
    var restarted = false;
    for (var i = 0; i < 100; i++)
    {
        if (File.Exists(markerPath) && ReadStartCount(markerPath) >= 2)
        {
            restarted = true;
            break;
        }
        await Task.Delay(200);
    }
    if (!restarted) throw new InvalidOperationException("Supervisor did not restart crashed child.");
    var diagnosed = false;
    for (var i = 0; i < 30; i++)
    {
        if (File.Exists(diagnostics))
        {
            using var input = new FileStream(diagnostics, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var json = JsonDocument.Parse(input);
            var rows = json.RootElement.GetProperty("processes").EnumerateArray().ToArray();
            diagnosed = rows.Any(x => x.GetProperty("name").GetString() == "simulated-device" &&
                x.GetProperty("state").GetString() == "running" &&
                x.GetProperty("lastExitCode").ValueKind == JsonValueKind.Number &&
                x.GetProperty("lastExitCode").GetInt32() == 17) &&
                rows.Any(x => x.GetProperty("name").GetString() == "unavailable-optional-component" &&
                    x.GetProperty("failureCount").GetInt32() > 0);
            if (diagnosed)
            {
                int pid = rows.Single(x => x.GetProperty("name").GetString() == "simulated-device")
                    .GetProperty("pid").GetInt32();
                ownedChild = Process.GetProcessById(pid);
                _ = ownedChild.Handle;
                break;
            }
        }
        await Task.Delay(200);
    }
    if (!diagnosed) throw new InvalidOperationException("Supervisor diagnostics did not report crash and recovery.");
    Console.WriteLine("PASS: supervisor isolated missing child and independently restarted the healthy child's injected crash.");
    if (OperatingSystem.IsWindows() && ownedChild is not null)
    {
        // Kill only the Supervisor; the OS job must terminate its child.
        supervisor.Kill(entireProcessTree: false);
        using var exitDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await supervisor.WaitForExitAsync(exitDeadline.Token);
        await ownedChild.WaitForExitAsync(exitDeadline.Token);
        Console.WriteLine("PASS: Windows job terminated child after abrupt Supervisor exit.");
    }
}
finally
{
    if (!supervisor.HasExited) supervisor.Kill(entireProcessTree: true);
    await supervisor.WaitForExitAsync();
    if (ownedChild is not null)
    {
        using (ownedChild)
        {
            if (!ownedChild.HasExited) ownedChild.Kill(entireProcessTree: true);
            await ownedChild.WaitForExitAsync();
        }
    }
}

if (OperatingSystem.IsWindows())
{
    // The foreground desktop owns the shutdown event. The smoke test uses
    // its own configuration with Host excluded, then confirms graceful exit.
    var foregroundConfig = Path.Combine(dir, "foreground.json");
    var foregroundMarker = Path.Combine(dir, "foreground-started.txt");
    var hostMarker = Path.Combine(dir, "host-must-not-start.txt");
    File.WriteAllText(foregroundConfig, JsonSerializer.Serialize(new
    {
        Processes = new[] {
            new { Name = "Station", Executable = "dotnet",
                Arguments = new[] { selfDll, "child", foregroundMarker }, WorkingDirectory = dir },
            new { Name = "Host", Executable = "dotnet",
                Arguments = new[] { selfDll, "child", hostMarker }, WorkingDirectory = dir }
        }
    }));
    string eventName = @"Local\SkyRoof-Test-" + Guid.NewGuid().ToString("N");
    using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
    var foregroundStart = new ProcessStartInfo("dotnet") { UseShellExecute = false };
    foreach (string argument in new[] { supervisorDll, "--config", foregroundConfig,
        "--foreground-parent", Environment.ProcessId.ToString(), "--foreground-stop-event", eventName })
        foregroundStart.ArgumentList.Add(argument);
    using var local = Process.Start(foregroundStart) ?? throw new InvalidOperationException("Foreground start failed.");
    try
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!File.Exists(foregroundMarker))
        {
            if (local.HasExited) throw new InvalidOperationException("Foreground supervisor exited early.");
            await Task.Delay(200, deadline.Token);
        }
        stop.Set();
        await local.WaitForExitAsync(deadline.Token);
        if (local.ExitCode != 0 || File.Exists(hostMarker))
            throw new InvalidOperationException("Foreground shutdown or Host exclusion failed.");
        Console.WriteLine("PASS: local foreground supervisor shuts down without launching Host.");
    }
    finally
    {
        if (!local.HasExited) local.Kill(entireProcessTree: true);
        await local.WaitForExitAsync();
    }
}

static int ReadStartCount(string path)
{
    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    using var reader = new StreamReader(stream);
    return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
}
