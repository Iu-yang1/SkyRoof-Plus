using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static partial class StationDataEndpoints
{
    internal static void MapStationData(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/station").RequireAuthorization();
        MapOperations(group);
        MapSstvLibrary(group);
        group.MapGet("/diagnostics", (HttpContext context, StationDeviceBridge bridge) =>
            QueryAsync(context, async token => await new StationRuntime.StationRuntimeClient(bridge.NativeChannel)
                .DiagnoseAsync(new(), deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token)));
        group.MapGet("/logbook/sync", (HttpContext context, StationDeviceBridge bridge,
            long? afterRevision, string? databaseId, int? limit) =>
            QueryAsync(context, async token => await new StationLogbook.StationLogbookClient(bridge.NativeChannel)
                .SyncAsync(new() { AfterRevision = afterRevision ?? 0, DatabaseId = databaseId ?? "", Limit = limit ?? 100 },
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token)));
    }

    private static async Task<IResult> QueryAsync(HttpContext context, Func<CancellationToken, Task<IMessage>> query)
    {
        if (!await LiveAudioWebSocket.StillAuthorizedAsync(context)) return Results.Forbid();
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            var response = await query(context.RequestAborted);
            return Results.Content(JsonFormatter.Default.Format(response), "application/json");
        }
        catch (RpcException ex)
        {
            var code = ex.StatusCode switch
            {
                StatusCode.InvalidArgument => 400,
                StatusCode.FailedPrecondition => 409,
                StatusCode.PermissionDenied => 403,
                StatusCode.NotFound => 404,
                StatusCode.AlreadyExists => 409,
                _ => 503
            };
            return Results.Problem(title: ex.StatusCode.ToString(),
                detail: code is 400 or 409 ? ex.Status.Detail : null, statusCode: code);
        }
    }
}
