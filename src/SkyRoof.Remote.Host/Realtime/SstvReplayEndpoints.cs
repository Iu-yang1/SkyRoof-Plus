using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static class SstvReplayEndpoints
{
    internal static async Task<IResult> ReplayAsync(string? mode, int? afShiftHz, bool? autoAfc,
        double? clockPpm, double? phaseMs, bool? headerless, int? filterPreset, int? blackOffsetHz,
        int? whiteOffsetHz, DspWaveformBridge dsp, HttpContext context)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        if (context.Request.ContentLength is not long length || length < 44 || length > 540 * 48000 * 2 + 65536 ||
            context.Request.ContentType != "audio/wav")
            return Results.BadRequest(new { error = "Expected 48 kHz mono PCM16 WAV." });
        try
        {
            var bytes = new byte[(int)length];
            await context.Request.Body.ReadExactlyAsync(bytes.AsMemory(), context.RequestAborted);
            var result = await dsp.ReplaySstvAsync(new SstvReplayRequest
            {
                Wav = ByteString.CopyFrom(bytes), Mode = mode ?? "", AfShiftHz = afShiftHz ?? 0,
                AutoAfc = autoAfc ?? true, ClockPpm = clockPpm ?? 0, PhaseMs = phaseMs ?? 0, Headerless = headerless ?? false,
                FilterPreset = filterPreset ?? 0, BlackOffsetHz = blackOffsetHz ?? 0, WhiteOffsetHz = whiteOffsetHz ?? 0
            }, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return Results.File(result.Png.ToByteArray(), "image/png");
        }
        catch (EndOfStreamException) { return Results.BadRequest(new { error = "Truncated SSTV WAV." }); }
        catch (RpcException error)
        { return Results.Problem(title: "SSTV redraw failed", detail: error.Status.Detail, statusCode: error.StatusCode == StatusCode.InvalidArgument ? 400 : 503); }
    }
}
