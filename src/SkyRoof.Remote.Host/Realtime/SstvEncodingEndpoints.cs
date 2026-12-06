using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static class SstvEncodingEndpoints
{
    internal static async Task<IResult> ModesAsync(DspWaveformBridge dsp, HttpContext context)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        try
        {
            var list = await dsp.ListSstvModesAsync(context.RequestAborted);
            return Results.Ok(list.Modes.Select(m => new { m.Name, m.Width, m.Height }));
        }
        catch (RpcException error) { return Results.Problem(title: error.Status.Detail, statusCode: 503); }
    }

    internal static async Task<IResult> EncodeAsync(string mode, string? callsign, bool? cw, bool? fsk, double? clockPpm, double? level,
        DspWaveformBridge dsp, HttpContext context)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        if (context.Request.ContentLength is not long length || length is < 1 or > 4194304 ||
            context.Request.ContentType != "image/png")
            return Results.BadRequest(new { error = "Expected a mode-sized PNG." });
        try
        {
            var bytes = new byte[(int)length];
            await context.Request.Body.ReadExactlyAsync(bytes.AsMemory(), context.RequestAborted);
            var wav = await dsp.EncodeSstvAsync(new SstvEncodeRequest { Mode = mode, Png = ByteString.CopyFrom(bytes),
                Callsign = callsign ?? "", IncludeCw = cw == true, IncludeFsk = fsk == true,
                ClockPpm = clockPpm ?? 0, Level = level ?? 1 }, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return Results.File(wav.Wav.ToByteArray(), "audio/wav");
        }
        catch (EndOfStreamException) { return Results.BadRequest(new { error = "Incomplete PNG upload." }); }
        catch (RpcException error)
        { return Results.Problem(title: error.Status.Detail, statusCode: error.StatusCode == StatusCode.InvalidArgument ? 400 : 503); }
    }
}
