using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static partial class StationDataEndpoints
{
    private static StationSstvLibrary.StationSstvLibraryClient SstvClient(StationDeviceBridge bridge) => new(bridge.NativeChannel);
    private static DateTime SstvDeadline => DateTime.UtcNow.AddSeconds(60);

    private static void MapSstvLibrary(RouteGroupBuilder group)
    {
        var library = group.MapGroup("/sstv-library").RequireAuthorization(policy => policy.RequireRole("Operator", "Administrator"));
        library.MapGet("", async (HttpContext c, StationDeviceBridge b) =>
        {
            if (!await TimedFt4Endpoints.IsOperatorAsync(c)) return Results.Forbid();
            return await QueryAsync(c, async t => await SstvClient(b).ListAsync(new(), deadline: SstvDeadline, cancellationToken: t));
        });
        library.MapGet("/{id}", GetSstvEntryAsync);
        library.MapPost("", SaveSstvEntryAsync);
        library.MapDelete("/{id}", async (string id, HttpContext c, StationDeviceBridge b) =>
        {
            if (!await TimedFt4Endpoints.IsOperatorAsync(c)) return Results.Forbid();
            return await QueryAsync(c, async t => await SstvClient(b).DeleteAsync(new() { Id = id },
                deadline: SstvDeadline, cancellationToken: t));
        });
    }

    private static async Task<IResult> GetSstvEntryAsync(string id, HttpContext context, StationDeviceBridge bridge)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        try
        {
            var value = await SstvClient(bridge).GetAsync(new() { Id = id },
                deadline: SstvDeadline, cancellationToken: context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return Results.File(value.ExchangeJson.ToByteArray(), "application/json");
        }
        catch (RpcException error)
        {
            return Results.Problem(title: error.Status.Detail, statusCode: error.StatusCode switch
            { StatusCode.InvalidArgument => 400, StatusCode.NotFound => 404, _ => 503 });
        }
    }

    private static async Task<IResult> SaveSstvEntryAsync(HttpContext context, StationDeviceBridge bridge)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        if (context.Request.ContentLength is not long length || length is < 1 or > 24 * 1024 * 1024)
            return Results.BadRequest(new { error = "Expected SSTV exchange JSON (at most 24 MiB)." });
        var bytes = new byte[(int)length];
        try { await context.Request.Body.ReadExactlyAsync(bytes.AsMemory(), context.RequestAborted); }
        catch (EndOfStreamException) { return Results.BadRequest(new { error = "Incomplete SSTV exchange." }); }
        return await QueryAsync(context, async t => await SstvClient(bridge).SaveAsync(
            new() { ExchangeJson = ByteString.CopyFrom(bytes) }, deadline: SstvDeadline, cancellationToken: t));
    }
}
