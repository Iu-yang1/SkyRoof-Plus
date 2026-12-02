using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static partial class StationDataEndpoints
{
    private static void MapRecorder(RouteGroupBuilder group)
    {
        group.MapGet("/recording/status", (HttpContext c, StationDeviceBridge b) =>
            QueryAsync(c, async t => await new StationRecorder.StationRecorderClient(b.NativeChannel).StatusAsync(new(),
                deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: t)));
        group.MapPost("/recording/start", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<StationRecordingStart>(c, true, async (r, t) =>
                await new StationRecorder.StationRecorderClient(b.NativeChannel).StartAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: t)));
        group.MapPost("/recording/stop", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<StationRecordingQuery>(c, true, async (r, t) =>
                await new StationRecorder.StationRecorderClient(b.NativeChannel).StopAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: t)));
        group.MapPost("/recording/list", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<StationRecordingListRequest>(c, false, async (r, t) =>
                await new StationRecorder.StationRecorderClient(b.NativeChannel).ListFilesAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: t)));
        group.MapPost("/recording/delete", (HttpContext c, StationDeviceBridge b) =>
            PostAsync<StationRecordingFileRequest>(c, true, async (r, t) =>
                await new StationRecorder.StationRecorderClient(b.NativeChannel).DeleteFileAsync(r,
                    deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: t)));
        group.MapGet("/recording/download", DownloadRecordingAsync);
    }

    private static async Task DownloadRecordingAsync(HttpContext context, StationDeviceBridge bridge, string name)
    {
        if (!await LiveAudioWebSocket.StillAuthorizedAsync(context))
        {
            context.Response.StatusCode = 403;
            return;
        }
        var token = context.RequestAborted;
        using var call = new StationRecorder.StationRecorderClient(bridge.NativeChannel)
            .Download(new() { Name = name }, cancellationToken: token);
        try
        {
            long offset = 0, total = -1;
            var nextCheck = DateTime.UtcNow.AddSeconds(1);
            while (await call.ResponseStream.MoveNext(token))
            {
                var chunk = call.ResponseStream.Current;
                if (offset == 0)
                {
                    total = chunk.TotalBytes;
                    context.Response.ContentType = "application/octet-stream";
                    context.Response.ContentLength = total;
                    context.Response.Headers.ContentDisposition = "attachment; filename*=UTF-8''" + Uri.EscapeDataString(name);
                    context.Response.Headers.CacheControl = "no-store";
                }
                if (chunk.Offset != offset || chunk.TotalBytes != total || chunk.Data.Length > total - offset)
                    throw new InvalidDataException("Recording stream offset mismatch.");
                if (DateTime.UtcNow >= nextCheck)
                {
                    if (!await LiveAudioWebSocket.StillAuthorizedAsync(context)) { context.Abort(); return; }
                    nextCheck = DateTime.UtcNow.AddSeconds(1);
                }
                await context.Response.Body.WriteAsync(chunk.Data.Memory, token);
                offset += chunk.Data.Length;
            }
            if (offset != total) throw new InvalidDataException("Incomplete recording stream.");
        }
        catch (RpcException ex) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = ex.StatusCode == StatusCode.NotFound ? 404 : 409;
            context.Response.ContentLength = null;
        }
        catch (Exception ex) when (ex is RpcException or InvalidDataException)
        {
            context.Abort();
        }
    }
}
