using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static class SstvReplayEndpoints
{
    internal sealed class Query
    {
        public string? Mode { get; init; }
        public int? AfShiftHz { get; init; }
        public bool? AutoAfc { get; init; }
        public double? ClockPpm { get; init; }
        public double? PhaseMs { get; init; }
        public bool? Headerless { get; init; }
        public int? FilterPreset { get; init; }
        public int? BlackOffsetHz { get; init; }
        public int? WhiteOffsetHz { get; init; }
    }

    internal static async Task<IResult> ReplayAsync([Microsoft.AspNetCore.Http.AsParameters] Query query, DspWaveformBridge dsp, HttpContext context)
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
                Wav = ByteString.CopyFrom(bytes), Mode = query.Mode ?? "", AfShiftHz = query.AfShiftHz ?? 0,
                AutoAfc = query.AutoAfc ?? true, ClockPpm = query.ClockPpm ?? 0, PhaseMs = query.PhaseMs ?? 0, Headerless = query.Headerless ?? false,
                FilterPreset = query.FilterPreset ?? 0, BlackOffsetHz = query.BlackOffsetHz ?? 0, WhiteOffsetHz = query.WhiteOffsetHz ?? 0
            }, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return Results.File(result.Png.ToByteArray(), "image/png");
        }
        catch (EndOfStreamException) { return Results.BadRequest(new { error = "Truncated SSTV WAV." }); }
        catch (RpcException error)
        { return Results.Problem(title: "SSTV redraw failed", detail: error.Status.Detail, statusCode: error.StatusCode == StatusCode.InvalidArgument ? 400 : 503); }
    }
}
