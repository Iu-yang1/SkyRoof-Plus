using Google.Protobuf;
using Grpc.Core;
using System.Security.Claims;
using System.Security.Cryptography;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static class SstvWaveformEndpoints
{
    private const int MaximumBytes = 540 * 48000 * 2;

    internal static void MapSstvWaveform(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/dsp/sstv")
            .RequireAuthorization(policy => policy.RequireRole("Operator", "Administrator"));
        group.MapPost("/transmit", TransmitAsync);
        group.MapGet("/progress/{jobId}", ProgressAsync);
        group.MapGet("/modes", SstvEncodingEndpoints.ModesAsync);
        group.MapPost("/encode", SstvEncodingEndpoints.EncodeAsync);
        group.MapPost("/replay", SstvReplayEndpoints.ReplayAsync);
    }

    private static async Task<IResult> ProgressAsync(string jobId, HttpContext context, StationDeviceBridge station)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            var progress = await new StationDevice.StationDeviceClient(station.NativeChannel).ReadTimedTxProgressAsync(
                new() { JobId = jobId, AuthorizedPrincipal = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "" },
                deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: context.RequestAborted);
            return Results.Ok(progress);
        }
        catch (RpcException error) when (error.StatusCode == StatusCode.NotFound) { return Results.NotFound(); }
        catch (RpcException error) { return Results.Problem(title: error.Status.Detail, statusCode: 503); }
    }

    private static async Task<IResult> TransmitAsync(string? jobId, HttpContext context, StationDeviceBridge station)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        if (jobId is not null && (!Guid.TryParse(jobId, out var supplied) || supplied == Guid.Empty)) return Results.BadRequest();
        if (context.Request.ContentLength is not long length || length < 2 || length > MaximumBytes || length % 2 != 0 ||
            context.Request.ContentType != "application/octet-stream")
            return Results.BadRequest(new { error = "Expected mono PCM16 at 48 kHz, up to 540 seconds." });
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        try
        {
            var bytes = new byte[(int)length];
            await context.Request.Body.ReadExactlyAsync(bytes.AsMemory(), lifetime.Token);
            if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
            var radio = await new StationDevice.StationDeviceClient(station.NativeChannel).ReadbackAsync(new DeviceReadbackRequest(),
                deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: lifetime.Token);
            var request = new TimedTxRequest
            {
                JobId = jobId ?? Guid.NewGuid().ToString("N"), SessionId = "sstv:" + context.TraceIdentifier,
                AuthorizedPrincipal = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "",
                FrequencyHz = radio.TxFrequencyHz, Mode = radio.TxMode, StartWhenReady = true,
                Pcm16 = ByteString.CopyFrom(bytes), Sha256 = Convert.ToHexString(SHA256.HashData(bytes))
            };
            var receipt = await TimedFt4Endpoints.AwaitAuthorizedAsync(context,
                station.RunTimedTxAsync(request, lifetime.Token), lifetime);
            return Results.Ok(new { receipt.JobId, receipt.State, receipt.SourceSamples, receipt.PlaybackBackend });
        }
        catch (EndOfStreamException) { return Results.BadRequest(new { error = "Truncated PCM upload." }); }
        catch (RpcException error) { return Results.Problem(title: "SSTV waveform TX failed", detail: error.Status.Detail, statusCode: 409); }
        finally { lifetime.Cancel(); }
    }
}
