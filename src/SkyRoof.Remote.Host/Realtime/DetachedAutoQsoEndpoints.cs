using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static class DetachedAutoQsoEndpoints
{
    internal static void MapDetachedAutoQso(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/station/auto-jobs")
            .RequireAuthorization(policy => policy.RequireRole("Operator", "Administrator"));
        group.MapPost("", StartAsync);
        group.MapGet("/active", (Delegate)ActiveAsync);
        group.MapGet("/{id}/events", (Delegate)EventsAsync);
        group.MapPost("/{id}/stop", StopAsync);
    }

    private static async Task<IResult> StartAsync(HttpContext context, StationDeviceBridge station)
    {
        if (context.User.FindFirst("skyroof_credential") is null)
            return Results.Problem(title: "Detached jobs require a station access token.", statusCode: 403);
        AutoQsoStart request;
        try
        {
            using var reader = new StreamReader(context.Request.Body);
            request = JsonParser.Default.Parse<AutoQsoStart>(await reader.ReadToEndAsync(context.RequestAborted));
        }
        catch (Exception error) when (error is InvalidJsonException or InvalidProtocolBufferException)
        { return Results.BadRequest(new { error = "Invalid automatic QSO request." }); }

        request.Detached = true;
        return await ExecuteAsync(context, async () =>
        {
            await AutoQsoIdentity.BindAsync(context, request);
            var job = await Client(station).StartAsync(request, deadline: DateTime.UtcNow.AddSeconds(20),
                cancellationToken: context.RequestAborted);
            return Results.Ok(Project(job));
        });
    }

    private static Task<IResult> ActiveAsync(HttpContext context, StationDeviceBridge station) =>
        ExecuteAsync(context, async () =>
        {
            var job = await Client(station).ActiveAsync(new(), deadline: DateTime.UtcNow.AddSeconds(5),
                cancellationToken: context.RequestAborted);
            return Results.Ok(new { job = job.Running && job.Detached && job.Owner == AutoQsoIdentity.Owner(context)
                ? Project(job) : null });
        });

    private static Task<IResult> EventsAsync(string id, long? after, HttpContext context, StationDeviceBridge station) =>
        ExecuteAsync(context, async () =>
        {
            var page = await Client(station).EventsAsync(Query(id, context, after ?? 0),
                deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: context.RequestAborted);
            if (!page.Status.Detached) return Results.NotFound();
            return Results.Ok(new { status = Project(page.Status),
                events = page.Events.Select(e => new { e.Sequence, e.State, e.Json }) });
        });

    private static Task<IResult> StopAsync(string id, HttpContext context, StationDeviceBridge station) =>
        ExecuteAsync(context, async () =>
        {
            var client = Client(station);
            var query = Query(id, context);
            var status = await client.StatusAsync(query, deadline: DateTime.UtcNow.AddSeconds(5),
                cancellationToken: context.RequestAborted);
            if (!status.Detached) return Results.NotFound();
            var stopped = await client.StopAsync(query, deadline: DateTime.UtcNow.AddSeconds(15),
                cancellationToken: context.RequestAborted);
            return Results.Ok(Project(stopped));
        });

    private static StationAutoQso.StationAutoQsoClient Client(StationDeviceBridge station) =>
        new(station.NativeChannel);

    private static AutoQsoQuery Query(string id, HttpContext context, long after = 0) =>
        new() { JobId = id, Owner = AutoQsoIdentity.Owner(context), AfterSequence = after };

    private sealed record JobView(string JobId, string Mode, string State, bool Running, long LastSequence);

    private static JobView Project(AutoQsoStatus status) =>
        new(status.JobId, status.Mode, status.State, status.Running, status.LastSequence);

    private static async Task<IResult> ExecuteAsync(HttpContext context, Func<Task<IResult>> action)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        if (!OperatingSystem.IsWindows()) return Results.StatusCode(501);
        context.Response.Headers.CacheControl = "no-store";
        try { return await action(); }
        catch (RpcException error)
        {
            int code = error.StatusCode switch
            {
                StatusCode.InvalidArgument => 400,
                StatusCode.Unauthenticated => 401,
                StatusCode.PermissionDenied => 403,
                StatusCode.NotFound => 404,
                StatusCode.AlreadyExists or StatusCode.FailedPrecondition => 409,
                _ => 503
            };
            return Results.Problem(title: error.Status.Detail, statusCode: code);
        }
    }
}
