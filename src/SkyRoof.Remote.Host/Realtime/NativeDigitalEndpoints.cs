using System.Security.Claims;
using System.Text.Json;
using Grpc.Core;
using SkyRoof.Remote.Foundation.Digital;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.SignalBus;

namespace SkyRoof.Remote.Host.Realtime;

internal static partial class NativeDigitalEndpoints
{
    private sealed record TransmitRequest(string Mode, string Message, long FrequencyHz, float AudioHz, float Gain, int PeriodSeconds, bool Odd);

    internal static void MapNativeDigital(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/dsp/native").RequireAuthorization();
        group.MapGet("", (Delegate)ReadAsync);
        group.MapPut("", ConfigureAsync).RequireAuthorization(policy => policy.RequireRole("Operator", "Administrator"));
        group.MapPost("/transmit", TransmitAsync).RequireAuthorization(policy => policy.RequireRole("Operator", "Administrator"));
        group.MapPost("/auto", RunAutomaticAsync).RequireAuthorization(policy => policy.RequireRole("Operator", "Administrator"));
    }

    private static async Task<IResult> ReadAsync(HttpContext context)
    {
        if (!await LiveAudioWebSocket.StillAuthorizedAsync(context)) return Results.Forbid();
        if (!OperatingSystem.IsWindows()) return Results.StatusCode(501);
        try
        {
            string name = Environment.GetEnvironmentVariable("SKYROOF_NATIVE_DIGITAL_RESULTS_BUS") ?? "skyroof-native-digital-results";
            using var ring = new NamedSignalRing(name, 64, 32768);
            var cursor = new SignalCursor();
            var rows = new List<JsonElement>();
            while (rows.Count < 64 && ring.TryReadNext(cursor, out var frame) && frame is not null)
            {
                using var json = JsonDocument.Parse(frame.Payload);
                rows.Add(json.RootElement.Clone());
            }
            return Results.Ok(new { epoch = ring.StreamEpoch, results = rows });
        }
        catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException)
        { return Results.Problem(title: "Native digital receiver unavailable", statusCode: 503); }
    }

    private static async Task<IResult> ConfigureAsync(NativeDigitalRxConfiguration config, HttpContext context, StationDeviceBridge station)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        try
        {
            var reply = await new DspWaveform.DspWaveformClient(station.NativeChannel)
                .ConfigureNativeDigitalAsync(config, deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: context.RequestAborted);
            return Results.Ok(reply);
        }
        catch (RpcException ex) { return Results.Problem(title: ex.Status.Detail, statusCode: 409); }
    }

    private static async Task<IResult> TransmitAsync(TransmitRequest request, HttpContext context, StationDeviceBridge station)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        if (request.FrequencyHz <= 0) return Results.BadRequest("TX frequency required.");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        try
        {
            var mode = request.Mode.ToUpperInvariant();
            var encoded = await new DspWaveform.DspWaveformClient(station.NativeChannel).EncodeNativeDigitalAsync(
                new NativeDigitalEncodeRequest { Mode = mode, Message = request.Message, AudioHz = request.AudioHz,
                    Gain = request.Gain, PeriodSeconds = request.PeriodSeconds },
                deadline: DateTime.UtcNow.AddSeconds(45), cancellationToken: lifetime.Token);
            long now = (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100;
            long delay = long.TryParse(Environment.GetEnvironmentVariable("SKYROOF_" + mode + "_TX_DELAY_MS"), out long ms) ? ms : 0;
            long target = NativeDigitalSlotTiming.Next(now, encoded.SlotSeconds, encoded.TxStartSamples12K, delay, request.Odd);
            var job = new TimedTxRequest { JobId = Guid.NewGuid().ToString("N"), SessionId = "native:" + context.TraceIdentifier,
                AuthorizedPrincipal = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", FrequencyHz = request.FrequencyHz,
                Mode = "USB-D", TargetUtcNanoseconds = target, Pcm16 = encoded.Waveform.Pcm16, Sha256 = encoded.Waveform.Sha256 };
            var result = await TimedFt4Endpoints.AwaitAuthorizedAsync(context, station.RunTimedTxAsync(job, lifetime.Token), lifetime);
            return Results.Ok(new { result.JobId, result.State, result.SourceSamples, targetUtc = DateTime.UnixEpoch.AddTicks(target / 100) });
        }
        catch (RpcException ex) { return Results.Problem(title: ex.Status.Detail, statusCode: 409); }
        finally { lifetime.Cancel(); }
    }
}
