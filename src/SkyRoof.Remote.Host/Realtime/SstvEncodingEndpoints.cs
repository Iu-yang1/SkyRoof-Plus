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
            return Results.Ok(list.Modes.Select(m => new { m.Name, m.Width, m.Height, m.HeaderMs, m.LineMs, m.Lines }));
        }
        catch (RpcException error) { return Results.Problem(title: error.Status.Detail, statusCode: 503); }
    }

    internal sealed class Query
    {
        public string Mode { get; init; } = "";
        public string? Callsign { get; init; }
        public bool? Cw { get; init; }
        public bool? Fsk { get; init; }
        public double? ClockPpm { get; init; }
        public double? Level { get; init; }
    }

    internal static async Task<IResult> EncodeAsync([Microsoft.AspNetCore.Http.AsParameters] Query query, DspWaveformBridge dsp, HttpContext context)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        if (string.IsNullOrWhiteSpace(query.Mode)) return Results.BadRequest(new { error = "SSTV mode required." });
        if (context.Request.ContentLength is not long length || length is < 1 or > 4194304 ||
            context.Request.ContentType != "image/png")
            return Results.BadRequest(new { error = "Expected a mode-sized PNG." });
        try
        {
            var bytes = new byte[(int)length];
            await context.Request.Body.ReadExactlyAsync(bytes.AsMemory(), context.RequestAborted);
            var wav = await dsp.EncodeSstvAsync(new SstvEncodeRequest { Mode = query.Mode, Png = ByteString.CopyFrom(bytes),
                Callsign = query.Callsign ?? "", IncludeCw = query.Cw == true, IncludeFsk = query.Fsk == true,
                ClockPpm = query.ClockPpm ?? 0, Level = query.Level ?? 1 }, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return Results.File(wav.Wav.ToByteArray(), "audio/wav");
        }
        catch (EndOfStreamException) { return Results.BadRequest(new { error = "Incomplete PNG upload." }); }
        catch (RpcException error)
        { return Results.Problem(title: error.Status.Detail, statusCode: error.StatusCode == StatusCode.InvalidArgument ? 400 : 503); }
    }
}
