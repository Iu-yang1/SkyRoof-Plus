using System.Globalization;
using System.Text.Json.Nodes;

namespace SkyRoof.RemoteDesktop;

internal static class StationHardwareFields
{
    internal static readonly IReadOnlyDictionary<string, string[]> Fields = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Device"] = [
            "SKYROOF_CAT_DIALECT", "SKYROOF_CAT_HOST", "SKYROOF_CAT_PORT",
            "SKYROOF_ICOM_LAN_HOST", "SKYROOF_ICOM_LAN_PORT", "SKYROOF_ICOM_LAN_USERNAME",
            "SKYROOF_ICOM_LAN_PASSWORD", "SKYROOF_ICOM_LAN_RX_RATE", "SKYROOF_ICOM_LAN_RX_CODEC",
            "SKYROOF_ICOM_LAN_TX_RATE", "SKYROOF_ICOM_LAN_RF_SCOPE", "SKYROOF_TX_AUDIO_ENDPOINT", "SKYROOF_TX_AUDIO_GAIN",
            "SKYROOF_ROTATOR_HOST", "SKYROOF_ROTATOR_PORT",
            "SKYROOF_ROTATOR_AZ_MIN", "SKYROOF_ROTATOR_AZ_MAX", "SKYROOF_ROTATOR_EL_MIN", "SKYROOF_ROTATOR_EL_MAX" ],
        ["Station"] = ["SKYROOF_SDR_DEVICE_ARGS", "SKYROOF_AFC_IF_DEVICE",
            "SKYROOF_AFC_IF_LOOPBACK", "SKYROOF_AFC_IF_CHANNEL"],
        ["Media"] = ["SKYROOF_RX_AUDIO_CHANNELS", "SKYROOF_SIGNALBUS_PROTOCOL"],
        ["Host"] = ["SKYROOF_ONVIF_ENDPOINT", "SKYROOF_ONVIF_USERNAME", "SKYROOF_ONVIF_PASSWORD"]
    };

    internal static bool IsSecret(string key) => key.EndsWith("_PASSWORD", StringComparison.Ordinal);

    internal static bool Contains(string process, string key) =>
        Fields.TryGetValue(process, out var keys) && keys.Contains(key, StringComparer.Ordinal);

    internal static void Validate(JsonObject document, string process, string key, string? value)
    {
        if (!Contains(process, key)) return;
        if (value?.Contains('\0') == true) throw new InvalidDataException("Environment values cannot contain NUL.");
        if (value is not null && key.EndsWith("_PORT", StringComparison.Ordinal) &&
            (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535))
            throw new InvalidDataException("Port must be between 1 and 65535.");
        if (key.StartsWith("SKYROOF_ROTATOR_", StringComparison.Ordinal) &&
            (key.EndsWith("_MIN", StringComparison.Ordinal) || key.EndsWith("_MAX", StringComparison.Ordinal)))
            ValidateLimits(StationConfigurationFields.ReadEnvironment(document, process), key, value);
    }

    private static void ValidateLimits(JsonObject environment, string key, string? value)
    {
        double Limit(string name, double fallback)
        {
            var text = key == name ? value : environment[name]?.GetValue<string>();
            if (text is null) return fallback;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double angle) ||
                !double.IsFinite(angle))
                throw new InvalidDataException("Rotator limit must be a finite angle.");
            return angle;
        }
        // Defaults and strict min/max ordering match RotatorService.
        if (Limit("SKYROOF_ROTATOR_AZ_MIN", 0) >= Limit("SKYROOF_ROTATOR_AZ_MAX", 450) ||
            Limit("SKYROOF_ROTATOR_EL_MIN", 0) >= Limit("SKYROOF_ROTATOR_EL_MAX", 180))
            throw new InvalidDataException("Rotator minimum must be below maximum.");
    }
}
