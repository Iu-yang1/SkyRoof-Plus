using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static class AutoQsoHttp
{
    internal static async Task RunAttachedAsync(HttpContext context, StationDeviceBridge station, AutoQsoStart request)
    {
        if (!OperatingSystem.IsWindows()) { context.Response.StatusCode = 501; return; }
        if (!await TimedFt4Endpoints.IsOperatorAsync(context)) { context.Response.StatusCode = 403; return; }
        if (!await StationRuntimeEndpoints.MatchExpectedInstanceAsync(context, station)) return;
        var client = new StationAutoQso.StationAutoQsoClient(station.NativeChannel);
        AutoQsoQuery? query = null;
        try
        {
            request.Detached = false;
            await AutoQsoIdentity.BindAsync(context, request);
            var job = await client.StartAsync(request, deadline: DateTime.UtcNow.AddSeconds(20),
                cancellationToken: context.RequestAborted);
            query = new AutoQsoQuery { JobId = job.JobId, Owner = request.Owner };
            context.Response.ContentType = "application/x-ndjson";
            context.Response.Headers.CacheControl = "no-store";
            await StreamAsync(context, client, query);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (RpcException error)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = error.StatusCode is StatusCode.InvalidArgument ? 400 :
                    error.StatusCode is StatusCode.PermissionDenied ? 403 : 409;
                await context.Response.WriteAsJsonAsync(new { error = error.Status.Detail });
            }
            else if (!context.RequestAborted.IsCancellationRequested)
                await context.Response.WriteAsync(System.Text.Json.JsonSerializer.Serialize(
                    new { state = "error", error = error.Status.Detail }) + "\n", context.RequestAborted);
        }
        finally
        {
            if (query is not null)
            {
                try { await client.StopAsync(query, deadline: DateTime.UtcNow.AddSeconds(8)); }
                catch (RpcException error)
                {
                    context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AutoQso")
                        .LogWarning(error, "Automatic QSO stop not confirmed; attached lease will expire.");
                }
            }
        }
    }

    private static async Task StreamAsync(HttpContext context, StationAutoQso.StationAutoQsoClient client, AutoQsoQuery query)
    {
        var token = context.RequestAborted;
        while (!token.IsCancellationRequested)
        {
            if (!await TimedFt4Endpoints.IsOperatorAsync(context))
                throw new RpcException(new Status(StatusCode.PermissionDenied, "Operator authorization revoked."));
            await client.RenewAsync(query, deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: token);
            var page = await client.EventsAsync(query, deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: token);
            foreach (var item in page.Events)
            {
                await context.Response.WriteAsync(item.Json + "\n", token);
                query.AfterSequence = item.Sequence;
            }
            await context.Response.Body.FlushAsync(token);
            if (!page.Status.Running && query.AfterSequence >= page.Status.LastSequence) return;
            await Task.Delay(250, token);
        }
    }
}
