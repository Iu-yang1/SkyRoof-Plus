using Grpc.Core;
using System.Security.Claims;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static class Arica2Endpoints
{
    internal static void MapArica2(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/dsp/arica2").RequireAuthorization();
        group.MapGet("/", Read);
        group.MapPut("/configuration", Configure).RequireAuthorization(p => p.RequireRole("Operator", "Administrator"));
        group.MapPost("/send", Send).RequireAuthorization(p => p.RequireRole("Operator", "Administrator"));
        group.MapPost("/stop", Stop).RequireAuthorization(p => p.RequireRole("Operator", "Administrator"));
        group.MapPost("/capture", NewCapture).RequireAuthorization(p => p.RequireRole("Operator", "Administrator"));
    }

    private static StationArica2.StationArica2Client Client(StationDeviceBridge bridge) => new(bridge.NativeChannel);
    private static object Map(Arica2WorkspaceSnapshot s) => new
    {
        configuration = new { s.Configuration.Callsign, s.Configuration.Mission, s.Configuration.StartUtcMs,
            s.Configuration.EndUtcMs, s.Configuration.Bt, s.Configuration.Amplitude, s.Configuration.PreambleFlags,
            s.Configuration.TailFlags, s.Configuration.Invert, s.Configuration.ExternalKiss },
        associatedCommandIds = s.AssociatedCommandIds.ToArray(), s.BeaconWindowEndUtcMs,
        commandIds = s.CommandIds.ToArray(), selectedCommandId = s.HasSelectedCommandId ? (int?)s.SelectedCommandId : null,
        groups = s.Groups.Select(g => new { g.Index, g.First, g.Last, g.Received }),
        s.ReceivedPackets, s.Conflicts, recommendedGroup = s.HasRecommendedGroup ? (int?)s.RecommendedGroup : null,
        jpeg = s.Jpeg.IsEmpty ? null : s.Jpeg.ToBase64(), s.RecoveredIntervals, s.ImageState,
        slots = s.Slots.Select(v => new { v.Id, v.State, v.Callsign, v.Message, v.ObservedUtcMs }),
        events = s.Events.ToArray(), s.TxState, s.Detail
    };
    private static IResult Error(RpcException e) => Results.Problem(title: "ARICA-2", detail: e.Status.Detail,
        statusCode: e.StatusCode == StatusCode.InvalidArgument ? 400 : e.StatusCode == StatusCode.Unavailable ? 503 : 409);

    private static async Task<IResult> Read(int? commandId, HttpContext context, StationDeviceBridge bridge)
    {
        if (!await LiveAudioWebSocket.StillAuthorizedAsync(context)) return Results.Forbid();
        var input = new Arica2ReadRequest();
        if (commandId is int id) input.CommandId = id;
        try { return Results.Ok(Map(await Client(bridge).ReadAsync(input, cancellationToken: context.RequestAborted))); }
        catch (RpcException e) { return Error(e); }
    }

    private static async Task<IResult> Configure(Arica2MissionConfiguration input, HttpContext context, StationDeviceBridge bridge)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        try { return Results.Ok(Map(await Client(bridge).ConfigureAsync(input, cancellationToken: context.RequestAborted))); }
        catch (RpcException e) { return Error(e); }
    }

    private static async Task<IResult> Send(Arica2SendRequest input, HttpContext context, StationDeviceBridge bridge)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        input.Principal = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        try
        {
            var running = Client(bridge).SendAsync(input, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: lifetime.Token).ResponseAsync;
            return Results.Ok(Map(await TimedFt4Endpoints.AwaitAuthorizedAsync(context, running, lifetime)));
        }
        catch (RpcException e) { return Error(e); }
        finally { lifetime.Cancel(); }
    }

    private static async Task<IResult> Stop(HttpContext context, StationDeviceBridge bridge)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        try { return Results.Ok(Map(await Client(bridge).StopAsync(new(), cancellationToken: context.RequestAborted))); }
        catch (RpcException e) { return Error(e); }
    }

    private static async Task<IResult> NewCapture(HttpContext context, StationDeviceBridge bridge)
    {
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) return Results.Forbid();
        try { return Results.Ok(Map(await Client(bridge).NewCaptureAsync(new(), cancellationToken: context.RequestAborted))); }
        catch (RpcException e) { return Error(e); }
    }
}
