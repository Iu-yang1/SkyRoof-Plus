using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using SkyRoof.Remote.Host.Identity;
using SkyRoof.RemoteDesktop;

namespace SkyRoof.Remote.Host.Realtime;

internal static class HardwareConfigurationEndpoints
{
    internal static void MapHardwareConfiguration(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/admin/hardware")
            .RequireAuthorization(policy => policy.RequireRole("Administrator"));
        group.MapGet("/", ReadAsync);
        group.MapPost("/", SaveAsync);
        group.MapPost("/batch", SaveBatchAsync);
    }

    private static async Task<bool> IsAdministratorAsync(HttpContext context, UserManager<StationUser> users)
    {
        if (!await LiveAudioWebSocket.StillAuthorizedAsync(context)) return false;
        var id = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = id is null ? null : await users.FindByIdAsync(id);
        return user is not null && await users.IsInRoleAsync(user, "Administrator");
    }

    private static string ConfigurationPath() =>
        Environment.GetEnvironmentVariable("SKYROOF_MANAGED_CONFIG_PATH") is { Length: > 0 } path
            ? path : throw new FileNotFoundException("Host has no managed Supervisor configuration.");

    private static async Task<IResult> ReadAsync(HttpContext context, UserManager<StationUser> users)
    {
        if (!await IsAdministratorAsync(context, users)) return Results.Forbid();
        context.Response.Headers.CacheControl = "no-store";
        return Execute(() => HardwareConfigurationStore.Read(ConfigurationPath()), false);
    }

    private static async Task<IResult> SaveAsync(HttpContext context, UserManager<StationUser> users,
        HardwareConfigurationEdit edit)
    {
        if (!await IsAdministratorAsync(context, users)) return Results.Forbid();
        context.Response.Headers.CacheControl = "no-store";
        return Execute(() => HardwareConfigurationStore.Save(ConfigurationPath(), edit), true);
    }

    private static async Task<IResult> SaveBatchAsync(HttpContext context, UserManager<StationUser> users,
        HardwareConfigurationBatch batch)
    {
        if (!await IsAdministratorAsync(context, users)) return Results.Forbid();
        context.Response.Headers.CacheControl = "no-store";
        return Execute(() => HardwareConfigurationStore.SaveBatch(ConfigurationPath(), batch), true);
    }

    private static IResult Execute(Func<HardwareConfigurationSnapshot> action, bool editing)
    {
        try { return Results.Ok(action()); }
        catch (StationConfigurationConflictException error)
        { return Results.Conflict(new { error = error.Message }); }
        catch (InvalidDataException error)
        { return editing ? Results.BadRequest(new { error = error.Message }) : Unavailable(); }
        catch (IOException) { return Unavailable(); }
        catch (UnauthorizedAccessException) { return Unavailable(); }
        catch (System.Text.Json.JsonException) { return Unavailable(); }
        catch (InvalidOperationException) { return Unavailable(); }
    }

    private static IResult Unavailable() =>
        Results.Problem(title: "Managed Supervisor configuration is unavailable or busy", statusCode: 503);
}
