using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static class TelemetryReplayEndpoints
{
    internal static void MapTelemetryReplay(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/telemetry-replay")
            .RequireAuthorization(policy => policy.RequireRole("Operator", "Administrator"));
        group.MapPut("/recordings/{id}", UploadAsync);
        group.MapPost("/inspect", InspectAsync);
        group.MapPost("/start", StartAsync);
        group.MapPost("/batch", BatchAsync);
        group.MapPost("/segments", SegmentsAsync);
        group.MapPost("/compare", CompareAsync);
        group.MapPost("/recover-arica", RecoverAricaAsync);
        group.MapGet("/jobs", ListAsync);
        group.MapGet("/jobs/{id}", StatusAsync);
        group.MapPost("/jobs/{id}/control/{operation}", ControlAsync);
        group.MapGet("/jobs/{id}/results", ResultsAsync);
        group.MapPost("/spectrum", SpectrumAsync);
        group.MapGet("/jobs/{id}/artifact/{name}", ArtifactAsync);
        group.MapPost("/reparse", ReparseAsync);
        group.MapPost("/export", ExportAsync);
        group.MapGet("/jobs/{id}/derived", DerivedAsync);
    }

    private static StationTelemetryReplay.StationTelemetryReplayClient Client(StationDeviceBridge bridge) =>
        new(bridge.NativeChannel);

    private static async Task<IResult> UploadAsync(string id, long offset, long total,
        HttpContext context, StationDeviceBridge bridge)
    {
        long length = context.Request.ContentLength ?? -1;
        if (length is < 0 or > 1048576) return Results.BadRequest("Upload chunks must be at most 1 MiB.");
        return await InvokeAsync(context, async token =>
        {
            byte[] data = new byte[(int)length];
            await context.Request.Body.ReadExactlyAsync(data.AsMemory(), token);
            return await Client(bridge).UploadAsync(new ReplayUpload
            {
                RecordingId = id, Offset = offset, TotalBytes = total, Data = ByteString.CopyFrom(data)
            }, cancellationToken: token);
        });
    }

    private static Task<IResult> InspectAsync(HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).InspectAsync(await ParseAsync<ReplayInput>(context, token),
            cancellationToken: token));

    private static Task<IResult> StartAsync(HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).StartAsync(await ParseAsync<ReplayStart>(context, token),
            cancellationToken: token));

    private static Task<IResult> SegmentsAsync(HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).StartSegmentsAsync(await ParseAsync<ReplayStart>(context, token),
            cancellationToken: token));

    private static Task<IResult> BatchAsync(HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).StartBatchAsync(await ParseAsync<ReplayBatchRequest>(context, token),
            cancellationToken: token));

    private static Task<IResult> CompareAsync(HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).CompareAsync(await ParseAsync<ReplayCompareRequest>(context, token),
            cancellationToken: token));

    private static Task<IResult> RecoverAricaAsync(HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).RecoverAricaAsync(await ParseAsync<ReplayAricaRecoveryRequest>(context, token),
            cancellationToken: token));

    private static Task<IResult> ListAsync(HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).ListAsync(new ReplayListRequest(), cancellationToken: token));

    private static Task<IResult> StatusAsync(string id, HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).StatusAsync(new ReplayJobKey { AttemptId = id },
            cancellationToken: token));

    private static Task<IResult> ControlAsync(string id, string operation, HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).ControlAsync(new ReplayControl
        { AttemptId = id, Operation = operation }, cancellationToken: token));

    private static Task<IResult> ResultsAsync(string id, string stream, long? cursor, HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).ResultsAsync(new ReplayPageRequest
        { AttemptId = id, Stream = stream, Cursor = cursor ?? 0 }, cancellationToken: token));

    private static Task<IResult> ReparseAsync(HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).ReparseAsync(await ParseAsync<ReplayReparseRequest>(context, token), cancellationToken: token));

    private static Task<IResult> ExportAsync(HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).ExportFramesAsync(await ParseAsync<ReplayExportRequest>(context, token), cancellationToken: token));

    private static Task<IResult> DerivedAsync(string id, HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).DerivedAsync(new ReplayJobKey { AttemptId = id }, cancellationToken: token));

    private static Task<IResult> SpectrumAsync(HttpContext context, StationDeviceBridge bridge) =>
        InvokeAsync(context, async token => await Client(bridge).SpectrumAsync(await ParseAsync<ReplayViewport>(context, token),
            cancellationToken: token));

    private static async Task<T> ParseAsync<T>(HttpContext context, CancellationToken token) where T : IMessage<T>, new()
    {
        using var reader = new StreamReader(context.Request.Body);
        return JsonParser.Default.Parse<T>(await reader.ReadToEndAsync(token));
    }

    private static async Task<IResult> InvokeAsync<T>(HttpContext context, Func<CancellationToken, Task<T>> action)
        where T : IMessage
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        try
        {
            var reply = await action(context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return Results.Content(JsonFormatter.Default.Format(reply), "application/json");
        }
        catch (RpcException error) { return Error(error); }
        catch (Exception error) when (error is IOException or InvalidJsonException or InvalidProtocolBufferException)
        { return Results.BadRequest(new { error = error.Message }); }
    }

    private static IResult Error(RpcException error) => Results.Problem(
        title: "Offline telemetry replay", detail: error.Status.Detail, statusCode: error.StatusCode switch
        {
            StatusCode.InvalidArgument => 400,
            StatusCode.NotFound => 404,
            StatusCode.FailedPrecondition or StatusCode.AlreadyExists => 409,
            StatusCode.PermissionDenied => 403,
            _ => 503
        });

    private static async Task ArtifactAsync(string id, string name, HttpContext context, StationDeviceBridge bridge)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context))
        {
            context.Response.StatusCode = 403;
            return;
        }
        try
        {
            using var call = Client(bridge).Artifact(new ReplayArtifactRequest { AttemptId = id, Name = name },
                cancellationToken: context.RequestAborted);
            context.Response.ContentType = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".jpg" => "image/jpeg", ".png" => "image/png", ".wav" => "audio/wav",
                ".txt" or ".log" or ".jsonl" => "text/plain", ".json" => "application/json",
                _ => "application/octet-stream"
            };
            context.Response.Headers.CacheControl = "no-store";
            while (await call.ResponseStream.MoveNext(context.RequestAborted))
                await context.Response.Body.WriteAsync(call.ResponseStream.Current.Data.Memory, context.RequestAborted);
        }
        catch (RpcException error)
        {
            if (context.Response.HasStarted) context.Abort();
            else await Error(error).ExecuteAsync(context);
        }
    }
}
