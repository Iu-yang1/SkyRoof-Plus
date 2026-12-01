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
            if (diagnosed) break;
        }
        await Task.Delay(200);
    }
    if (!diagnosed) throw new InvalidOperationException("Supervisor diagnostics did not report crash and recovery.");
    Console.WriteLine("PASS: supervisor isolated missing child and independently restarted the healthy child's injected crash.");
}
finally
{
    if (!supervisor.HasExited) supervisor.Kill(entireProcessTree: true);
    await supervisor.WaitForExitAsync();
}

static int ReadStartCount(string path)
{
    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    using var reader = new StreamReader(stream);
    return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
}
