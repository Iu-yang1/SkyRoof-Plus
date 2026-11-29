using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using SkyRoof.Remote.Host.Identity;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static class NativeRpcContext
{
    internal static string ClientId(ServerCallContext context)
    {
        string id = context.GetHttpContext().Request.Headers["x-skyroof-client"].ToString();
        if (!id.StartsWith("desktop-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(id[8..], "N", out _))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid desktop session ID."));
        return id;
    }

    internal static string Principal(ServerCallContext context) =>
        context.GetHttpContext().User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? throw new RpcException(new Status(StatusCode.Unauthenticated, "Missing principal."));

    internal static string Session(ServerCallContext context)
    {
        string credential = context.GetHttpContext().User.FindFirstValue("skyroof_credential")
            ?? throw new RpcException(new Status(StatusCode.Unauthenticated, "Missing token credential."));
        return "wan-" + Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(Principal(context) + ":" + credential + ":" + ClientId(context))));
    }

    internal static DeviceSnapshot Project(DeviceSnapshot snapshot, ServerCallContext context)
    {
        if (snapshot.ActiveSessionId == Session(context))
            snapshot.ActiveSessionId = ClientId(context);
        return snapshot;
    }

    internal static DateTime? Deadline(ServerCallContext context) =>
        context.Deadline == DateTime.MaxValue ? null : context.Deadline;

    // Never extend a revoked or expired token into an indefinite stream or TX.
    internal static async Task<T> WithLeaseAsync<T>(ServerCallContext context,
        Func<CancellationToken, Task<T>> operation)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        var monitor = MonitorAsync(context, cts);
        try { return await operation(cts.Token); }
        finally
        {
            await cts.CancelAsync();
            await monitor;
        }
    }

    private static async Task MonitorAsync(ServerCallContext context, CancellationTokenSource lease)
    {
        var http = context.GetHttpContext();
        var scopeFactory = http.RequestServices.GetRequiredService<IServiceScopeFactory>();
        string user = Principal(context);
        string credential = http.User.FindFirstValue("skyroof_credential") ?? "";
        if (!Guid.TryParse(credential, out var id)) { await lease.CancelAsync(); return; }
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(lease.Token))
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<StationIdentityDb>();
                var credentialRow = await db.AccessTokens.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id &&
                    t.OwnerUserId == user && t.RevokedUtc == null, lease.Token);
                var account = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == user, lease.Token);
                if (credentialRow is null || credentialRow.ExpiresUtc <= DateTimeOffset.UtcNow ||
                    account is null || account.LockoutEnd > DateTimeOffset.UtcNow)
                { await lease.CancelAsync(); return; }
                if (http.User.IsInRole("Operator") || http.User.IsInRole("Administrator"))
                {
                    var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<StationUser>>();
                    var roles = await users.GetRolesAsync(account);
                    if (!roles.Contains("Operator") && !roles.Contains("Administrator"))
                    { await lease.CancelAsync(); return; }
                }
            }
        }
        catch (OperationCanceledException) when (lease.IsCancellationRequested) { }
        catch (Exception error)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("NativeRpcLease")
                .LogWarning(error, "Cannot renew native client authorization lease.");
            await lease.CancelAsync();
        }
    }
}
