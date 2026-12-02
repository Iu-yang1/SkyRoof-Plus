using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed partial class StationRuntimeService
{
    public override async Task<StationDiagnostics> Diagnose(StationRuntimeQuery request, ServerCallContext context)
    {
        var token = context.CancellationToken;
        var result = new StationDiagnostics
        {
            UtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            StationId = Environment.GetEnvironmentVariable("SKYROOF_STATION_ID")?.Trim() ?? "default"
        };
        ReadSupervisor(result);
        result.Components.AddRange(StationStorageDiagnostics.Read());
        result.Components.Add(new StationComponentDiagnostic { Name = "Station RPC", State = "ready", Pid = Environment.ProcessId });
        var probes = await Task.WhenAll(
            Probe("Device CAT", async () =>
            {
                var radio = await device.Cat.ReadbackAsync(new DeviceReadbackRequest(),
                    deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: token);
                return radio.ActualPtt ? "PTT asserted" : "RX";
            }),
            Probe("DSP RPC", async () =>
            {
                await dsp.Client.GetCwHistoryAsync(new CwHistoryRequest(),
                    deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: token);
                return "CW history query reachable";
            }),
            Probe("Media RX", () => ReadMediaAsync(token)));
        result.Components.AddRange(probes);
        return result;
    }

    private static async Task<StationComponentDiagnostic> Probe(string name, Func<Task<string>> action)
    {
        try { return new() { Name = name, State = "reachable", Detail = await action() }; }
        catch (RpcException ex) { return new() { Name = name, State = "unavailable", Detail = ex.StatusCode.ToString() }; }
        catch (IOException) { return new() { Name = name, State = "unavailable", Detail = "IPC I/O failure" }; }
    }

    private static async Task<string> ReadMediaAsync(CancellationToken token)
    {
        var pipe = Environment.GetEnvironmentVariable("SKYROOF_MEDIA_PIPE") ?? "skyroof-station-media";
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, ct) =>
            {
                var stream = LocalPipeClient.Create(pipe);
                try { await stream.ConnectAsync(2000, ct); return stream; }
                catch { await stream.DisposeAsync(); throw; }
            }
        };
        using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions { HttpHandler = handler });
        var receipt = await new MediaIngress.MediaIngressClient(channel).GetRxStatusAsync(new RxStatusQuery(),
            deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: token);
        return $"active={receipt.StreamActive}; frames={receipt.FramesWritten}; missing={receipt.DatagramsMissing}";
    }

    private static void ReadSupervisor(StationDiagnostics result)
    {
        var path = Environment.GetEnvironmentVariable("SKYROOF_SUPERVISOR_DIAGNOSTICS");
        if (string.IsNullOrWhiteSpace(path)) { result.SupervisorState = "not-configured"; return; }
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var json = JsonDocument.Parse(file);
            var root = json.RootElement;
            var age = result.UtcMs - root.GetProperty("utcMs").GetInt64();
            result.SupervisorState = age is >= 0 and <= 5000 ? "fresh" : "stale";
            foreach (var row in root.GetProperty("processes").EnumerateArray())
            {
                var item = new StationComponentDiagnostic
                {
                    Name = row.GetProperty("name").GetString() ?? "",
                    State = row.GetProperty("state").GetString() ?? "",
                    Pid = row.GetProperty("pid").GetInt32(),
                    FailureCount = row.GetProperty("failureCount").GetInt32()
                };
                if (row.GetProperty("lastExitCode") is { ValueKind: JsonValueKind.Number } exit && exit.TryGetInt32(out var code)) item.ExitCode = code;
                result.Components.Add(item);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        { result.SupervisorState = "unavailable"; }
    }
}
