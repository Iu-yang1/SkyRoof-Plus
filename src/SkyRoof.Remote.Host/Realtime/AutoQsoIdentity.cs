using System.Security.Claims;
using Grpc.Core;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SkyRoof.Remote.Host.Identity;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

internal static class AutoQsoIdentity
{
    internal static string Owner(HttpContext context) =>
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ??
        throw new RpcException(new Status(StatusCode.Unauthenticated, "Missing operator identity."));

    internal static async Task BindAsync(HttpContext context, AutoQsoStart request)
    {
        request.Owner = Owner(context);
        request.CredentialId = context.User.FindFirstValue("skyroof_credential") ?? "";
        request.AuthorizationExpiresUtcMs = 0;
        if (request.CredentialId.Length == 0)
        {
            if (request.Detached) throw new RpcException(new Status(StatusCode.PermissionDenied,
                "Detached automatic QSO requires a station access token."));
            return;
        }
        var db = context.RequestServices.GetRequiredService<StationIdentityDb>();
        var id = Guid.Parse(request.CredentialId);
        var row = await db.AccessTokens.AsNoTracking().SingleOrDefaultAsync(t =>
            t.Id == id && t.OwnerUserId == request.Owner && t.RevokedUtc == null, context.RequestAborted);
        if (row is null || row.ExpiresUtc <= DateTimeOffset.UtcNow)
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Access token expired or revoked."));
        request.AuthorizationExpiresUtcMs = row.ExpiresUtc.ToUnixTimeMilliseconds();
    }

    internal static async Task<bool> StillAuthorizedAsync(IServiceProvider services, AutoQsoStatus job, CancellationToken token)
    {
        var users = services.GetRequiredService<UserManager<StationUser>>();
        var user = await users.FindByIdAsync(job.Owner);
        if (user is null || user.LockoutEnd > DateTimeOffset.UtcNow) return false;
        var roles = await users.GetRolesAsync(user);
        if (!roles.Contains("Operator") && !roles.Contains("Administrator")) return false;
        if (job.CredentialId.Length == 0) return true;
        var db = services.GetRequiredService<StationIdentityDb>();
        if (!Guid.TryParse(job.CredentialId, out var id)) return false;
        var row = await db.AccessTokens.AsNoTracking().SingleOrDefaultAsync(t =>
            t.Id == id && t.OwnerUserId == job.Owner && t.RevokedUtc == null, token);
        return row is not null && row.ExpiresUtc > DateTimeOffset.UtcNow;
    }
}
