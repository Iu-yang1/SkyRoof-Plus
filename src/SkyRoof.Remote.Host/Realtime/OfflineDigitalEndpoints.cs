using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Http.Features;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static class OfflineDigitalEndpoints
{
    internal static void MapOfflineDigital(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/dsp/offline")
            .RequireAuthorization(policy => policy.RequireRole("Operator", "Administrator"));
        group.MapPost("/slot", DecodeSlotAsync);
        group.MapPost("/q65-series", DecodeSeriesAsync);
    }

    private static Task<IResult> DecodeSlotAsync(string mode, float? rxHz, float? toleranceHz,
        HttpContext context, StationDeviceBridge station) => ExecuteAsync(context, async () =>
    {
        string normalized = mode.ToUpperInvariant();
        var config = normalized == "Q65" ? ReadQ65(context) : null;
        int samples = normalized switch
        {
            "FT4" => 290304,
            "FT8" or "MSK144" => 720000,
            "WSPR" => 5760000,
            "Q65" when config is not null => Q65Samples(config),
            _ => throw new InvalidDataException("Unknown offline digital mode.")
        };
        ConfigureBody(context, samples * 2L);
        var bytes = await ReadSlotAsync(context, samples);
        await RequireEndAsync(context);
        var request = new OfflineAfDecodeRequest { Mode = normalized, SampleRate = 48000,
            Pcm16 = ByteString.CopyFrom(bytes), Q65 = config };
        if (rxHz.HasValue) request.RxHz = rxHz.Value;
        if (toleranceHz.HasValue) request.ToleranceHz = toleranceHz.Value;
        var result = await Client(station).DecodeOfflineAfAsync(request,
            deadline: DateTime.UtcNow.AddMinutes(3), cancellationToken: context.RequestAborted);
        return Results.Content(JsonFormatter.Default.Format(result), "application/json");
    });

    private static Task<IResult> DecodeSeriesAsync(int count, int stride, HttpContext context,
        StationDeviceBridge station) => ExecuteAsync(context, async () =>
    {
        if (count < 1 || stride is not (1 or 2))
            throw new InvalidDataException("Q65 series needs a positive count and stride 1 or 2.");
        var config = ReadQ65(context);
        int samples = Q65Samples(config);
        ConfigureBody(context, checked(samples * 2L * count));
        using var call = Client(station).DecodeOfflineQ65(cancellationToken: context.RequestAborted);
        var rows = new List<string>();
        for (int i = 0; i < count; i++)
        {
            if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
            var bytes = await ReadSlotAsync(context, samples);
            long period = (long)i * stride;
            await call.RequestStream.WriteAsync(new OfflineQ65Slot
            { PeriodIndex = period, Config = config, Pcm16 = ByteString.CopyFrom(bytes) }, context.RequestAborted);
            if (!await call.ResponseStream.MoveNext(context.RequestAborted) || call.ResponseStream.Current.PeriodIndex != period)
                throw new InvalidDataException("Missing or mismatched Q65 result.");
            rows.Add(JsonFormatter.Default.Format(call.ResponseStream.Current));
        }
        await RequireEndAsync(context);
        await call.RequestStream.CompleteAsync();
        if (await call.ResponseStream.MoveNext(context.RequestAborted))
            throw new InvalidDataException("Unexpected extra Q65 result.");
        return Results.Content("[" + string.Join(",", rows) + "]", "application/json");
    });

    private static DspWaveform.DspWaveformClient Client(StationDeviceBridge station) => new(station.NativeChannel);

    private static Q65RxConfiguration ReadQ65(HttpContext context) =>
        JsonParser.Default.Parse<Q65RxConfiguration>(context.Request.Headers["X-SkyRoof-Q65"].ToString());

    private static int Q65Samples(Q65RxConfiguration config)
    {
        string mode = config.Submode.ToUpperInvariant();
        if (mode.Length < 2 || !int.TryParse(mode[..^1], out int seconds) || seconds is not (15 or 30 or 60 or 120 or 300))
            throw new InvalidDataException("Invalid Q65 submode.");
        return seconds * 48000;
    }

    private static void ConfigureBody(HttpContext context, long expected)
    {
        if (context.Request.ContentLength is long length && length != expected)
            throw new InvalidDataException("PCM upload length does not match selected slot geometry.");
        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = expected;
    }

    private static async Task<byte[]> ReadSlotAsync(HttpContext context, int samples)
    {
        var buffer = new byte[samples * 2];
        await context.Request.Body.ReadExactlyAsync(buffer.AsMemory(), context.RequestAborted);
        return buffer;
    }

    private static async Task RequireEndAsync(HttpContext context)
    {
        if (await context.Request.Body.ReadAsync(new byte[1].AsMemory(), context.RequestAborted) != 0)
            throw new InvalidDataException("Unexpected trailing PCM data.");
    }

    private static async Task<IResult> ExecuteAsync(HttpContext context, Func<Task<IResult>> action)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        context.Response.Headers.CacheControl = "no-store";
        try { return await action(); }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException or InvalidJsonException or InvalidProtocolBufferException)
        { return Results.BadRequest(new { error = error.Message }); }
        catch (RpcException error)
        {
            return Results.Problem(title: error.Status.Detail,
                statusCode: error.StatusCode == StatusCode.InvalidArgument ? 400 : 503);
        }
    }
}
