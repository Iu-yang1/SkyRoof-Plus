using Google.Protobuf;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static partial class StationDataEndpoints
{
    private static void MapOperations(RouteGroupBuilder group)
    {
        MapRecorder(group);
        MapAfc(group);
        MapSchedule(group);
        MapGroups(group);
        group.MapPost("/logbook/reconcile-batch", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<ExternalBatchRequest>(c, true, async (r, t) =>
                await new StationLogbook.StationLogbookClient(b.NativeChannel).ReconcileBatchAsync(r,
                    deadline: DateTime.UtcNow.AddMinutes(5), cancellationToken: t)));
        group.MapPost("/logbook/reconcile", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<ExternalReconcileRequest>(c, true, async (r, t) =>
                await new StationLogbook.StationLogbookClient(b.NativeChannel).ReconcileExternalAsync(r,
                    deadline: DateTime.UtcNow.AddMinutes(2), cancellationToken: t)));
        group.MapPost("/logbook/external-sync", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<ExternalLogSyncRequest>(c, true, async (r, t) =>
                await new StationLogbook.StationLogbookClient(b.NativeChannel).SyncExternalAsync(r,
                    deadline: DateTime.UtcNow.AddMinutes(3), cancellationToken: t)));
        group.MapPost("/logbook/import", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<QsoImportRequest>(c, true, async (r, t) =>
                await new StationLogbook.StationLogbookClient(b.NativeChannel).ImportAdifAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: t)));
        group.MapPost("/passes", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<PassSearchRequest>(c, false, async (r, t) =>
                await new StationTracking.StationTrackingClient(b.NativeChannel).PlanPassesAsync(r,
                    deadline: DateTime.UtcNow.AddMinutes(2), cancellationToken: t)));
        group.MapPost("/groundtrack", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<GroundTrackRequest>(c, false, async (r, t) =>
                await new StationTracking.StationTrackingClient(b.NativeChannel).GroundTrackAsync(r,
                    deadline: DateTime.UtcNow.AddMinutes(2), cancellationToken: t)));
        group.MapPost("/logbook/search", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<QsoSearch>(c, false, async (r, t) =>
                await new StationLogbook.StationLogbookClient(b.NativeChannel).SearchAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: t)));
        group.MapPost("/logbook/export", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<QsoSearch>(c, false, async (r, t) =>
                await new StationLogbook.StationLogbookClient(b.NativeChannel).ExportAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(30), cancellationToken: t)));
        group.MapPost("/logbook/mutate", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<QsoMutationRequest>(c, true, async (r, t) =>
                await new StationLogbook.StationLogbookClient(b.NativeChannel).MutateAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: t)));
        group.MapPost("/logbook/save", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<QsoRecord>(c, true, async (r, t) =>
                await new StationLogbook.StationLogbookClient(b.NativeChannel).SaveAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: t)));
    }

    private static async Task<IResult> PostAsync<T>(HttpContext context, bool write,
        Func<T, CancellationToken, Task<IMessage>> query) where T : IMessage<T>, new()
    {
        if (write && !await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        if (!await LiveAudioWebSocket.StillAuthorizedAsync(context)) return Results.Forbid();
        T request;
        try
        {
            using var reader = new StreamReader(context.Request.Body);
            request = JsonParser.Default.Parse<T>(await reader.ReadToEndAsync(context.RequestAborted));
        }
        catch (Exception ex) when (ex is InvalidJsonException or InvalidProtocolBufferException)
        {
            return Results.BadRequest(new { error = "Invalid protobuf JSON." });
        }
        return await QueryAsync(context, token => query(request, token));
    }
}
