using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using SkyRoof.Remote.Host.Identity;
using SkyRoof.RemoteDesktop;

namespace SkyRoof.Remote.Host.Realtime;

internal sealed record HardwareConfigurationEdit(string Revision, string Process, string Key, string? Value);
internal sealed record HardwareField(string Process, string Key, string? Value, bool Secret, bool Configured);

internal static class HardwareConfigurationEndpoints
{
    // Expose hardware configuration, not executable paths, arbitrary environment,
    // authentication databases or service-account/IPC authorization.
    private static readonly Dictionary<string, string[]> Fields = new(StringComparer.Ordinal)
    {
        ["Device"] = [
            "SKYROOF_CAT_DIALECT", "SKYROOF_CAT_HOST", "SKYROOF_CAT_PORT",
            "SKYROOF_ICOM_LAN_HOST", "SKYROOF_ICOM_LAN_PORT", "SKYROOF_ICOM_LAN_USERNAME",
            "SKYROOF_ICOM_LAN_PASSWORD", "SKYROOF_ICOM_LAN_RX_RATE", "SKYROOF_ICOM_LAN_RX_CODEC",
            "SKYROOF_ICOM_LAN_TX_RATE", "SKYROOF_ICOM_LAN_RF_SCOPE",
            "SKYROOF_ROTATOR_HOST", "SKYROOF_ROTATOR_PORT",
            "SKYROOF_ROTATOR_AZ_MIN", "SKYROOF_ROTATOR_AZ_MAX", "SKYROOF_ROTATOR_EL_MIN", "SKYROOF_ROTATOR_EL_MAX" ],
        ["Station"] = ["SKYROOF_SDR_DEVICE_ARGS", "SKYROOF_AFC_IF_DEVICE",
            "SKYROOF_AFC_IF_LOOPBACK", "SKYROOF_AFC_IF_CHANNEL"],
        ["Media"] = ["SKYROOF_RX_AUDIO_CHANNELS", "SKYROOF_SIGNALBUS_PROTOCOL"],
        ["Host"] = ["SKYROOF_ONVIF_ENDPOINT", "SKYROOF_ONVIF_USERNAME", "SKYROOF_ONVIF_PASSWORD"]
    };

    internal static void MapHardwareConfiguration(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/admin/hardware")
            .RequireAuthorization(policy => policy.RequireRole("Administrator"));
        group.MapGet("/", ReadAsync);
        group.MapPost("/", SaveAsync);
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
        try { return Snapshot(ConfigurationPath()); }
        catch (IOException) { return Unavailable(); }
        catch (UnauthorizedAccessException) { return Unavailable(); }
        catch (System.Text.Json.JsonException) { return Unavailable(); }
        catch (InvalidOperationException) { return Unavailable(); }
    }

    private static IResult Snapshot(string path)
    {
        string text = File.ReadAllText(path);
        var document = StationConfigurationFile.Parse(text);
        var fields = new List<HardwareField>();
        foreach (var (process, keys) in Fields)
        {
            var environment = StationConfigurationFields.ReadEnvironment(document, process);
            foreach (var key in keys)
            {
                bool secret = key.EndsWith("_PASSWORD", StringComparison.Ordinal);
                var value = environment[key]?.GetValue<string>();
                fields.Add(new(process, key, secret ? null : value, secret, value is not null));
            }
        }
        return Results.Ok(new { revision = StationConfigurationFile.Revision(text), fields, restartRequired = true });
    }

    private static async Task<IResult> SaveAsync(HttpContext context, UserManager<StationUser> users,
        HardwareConfigurationEdit edit)
    {
        if (!await IsAdministratorAsync(context, users)) return Results.Forbid();
        context.Response.Headers.CacheControl = "no-store";
        if (edit.Process is null || edit.Key is null || !Fields.TryGetValue(edit.Process, out var keys) ||
            !keys.Contains(edit.Key, StringComparer.Ordinal))
            return Results.BadRequest(new { error = "Unknown hardware configuration field." });
        try
        {
            Validate(edit.Key, edit.Value);
            string path = ConfigurationPath();
            var document = StationConfigurationFile.Parse(File.ReadAllText(path));
            StationConfigurationFields.SetEnvironment(document, edit.Process, edit.Key, edit.Value);
            StationConfigurationFile.Save(path, edit.Revision, document);
            return Snapshot(path);
        }
        catch (StationConfigurationConflictException error)
        { return Results.Conflict(new { error = error.Message }); }
        catch (InvalidDataException error)
        { return Results.BadRequest(new { error = error.Message }); }
        catch (IOException) { return Unavailable(); }
        catch (UnauthorizedAccessException) { return Unavailable(); }
        catch (System.Text.Json.JsonException) { return Unavailable(); }
        catch (InvalidOperationException) { return Unavailable(); }
    }

    private static void Validate(string key, string? value)
    {
        if (value is null) return;
        if (value.Contains('\0')) throw new InvalidDataException("Environment values cannot contain NUL.");
        if (key.EndsWith("_PORT", StringComparison.Ordinal) &&
            (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535))
            throw new InvalidDataException("Port must be between 1 and 65535.");
        if ((key.EndsWith("_MIN", StringComparison.Ordinal) || key.EndsWith("_MAX", StringComparison.Ordinal)) &&
            (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double angle) || !double.IsFinite(angle)))
            throw new InvalidDataException("Rotator limit must be a finite angle.");
    }

    private static IResult Unavailable() =>
        Results.Problem(title: "Managed Supervisor configuration is unavailable or busy", statusCode: 503);
}
