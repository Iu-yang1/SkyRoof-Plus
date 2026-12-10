using System.Globalization;
using System.Text.Json.Nodes;

namespace SkyRoof.RemoteDesktop;

internal static class StationHardwareFields
{
    internal static readonly IReadOnlyDictionary<string, string[]> Fields = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Device"] = [
            "SKYROOF_CAT_DIALECT", "SKYROOF_CAT_HOST", "SKYROOF_CAT_PORT", "SKYROOF_TX_CTCSS_TENTHS",
            "SKYROOF_ICOM_LAN_MODEL", "SKYROOF_ICOM_LAN_HOST", "SKYROOF_ICOM_LAN_PORT", "SKYROOF_ICOM_LAN_USERNAME",
            "SKYROOF_ICOM_LAN_PASSWORD", "SKYROOF_ICOM_SPLIT_RX_VFO", "SKYROOF_ICOM_LAN_RX_RATE", "SKYROOF_ICOM_LAN_RX_CODEC",
            "SKYROOF_ICOM_LAN_TX_RATE", "SKYROOF_ICOM_LAN_RF_SCOPE", "SKYROOF_TX_AUDIO_ENDPOINT", "SKYROOF_TX_AUDIO_GAIN",
            "SKYROOF_ROTATOR_HOST", "SKYROOF_ROTATOR_PORT", "SKYROOF_ROTATOR_DIALECT", "SKYROOF_ROTATOR_PARK_PROFILE",
            "SKYROOF_ROTATOR_AZ_MIN", "SKYROOF_ROTATOR_AZ_MAX", "SKYROOF_ROTATOR_EL_MIN", "SKYROOF_ROTATOR_EL_MAX",
            "SKYROOF_ROTATOR_AZ_OFFSET_DEG", "SKYROOF_ROTATOR_EL_OFFSET_DEG" ],
        ["Station"] = ["SKYROOF_ROTATOR_OPTIMIZE_PATH", "SKYROOF_SDR_DEVICE_ARGS", "SKYROOF_AFC_IF_DEVICE",
            "SKYROOF_AFC_IF_LOOPBACK", "SKYROOF_AFC_IF_CHANNEL", "SKYROOF_RECORDING_RETENTION_DAYS", "SKYROOF_AUTO_QSO_RETENTION_DAYS"],
        ["Dsp"] = ["SKYROOF_TELEMETRY_RETENTION_DAYS"],
        ["Media"] = ["SKYROOF_RX_AUDIO_CHANNELS", "SKYROOF_SIGNALBUS_PROTOCOL"],
        ["Host"] = ["SKYROOF_ONVIF_ENDPOINT", "SKYROOF_ONVIF_USERNAME", "SKYROOF_ONVIF_PASSWORD"]
    };

    internal static bool IsSecret(string key) => key.EndsWith("_PASSWORD", StringComparison.Ordinal);

    internal static bool Contains(string process, string key) =>
        Fields.TryGetValue(process, out var keys) && keys.Contains(key, StringComparer.Ordinal);

    internal static void Validate(JsonObject document, string process, string key, string? value, bool deferLimits = false)
    {
        if (!Contains(process, key)) return;
        if (value?.Contains('\0') == true) throw new InvalidDataException("Environment values cannot contain NUL.");
        if (value is not null && key.EndsWith("_PORT", StringComparison.Ordinal) &&
            (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535))
            throw new InvalidDataException("Port must be between 1 and 65535.");
        ValidateScalar(key, value);
        if (!deferLimits && key.StartsWith("SKYROOF_ROTATOR_", StringComparison.Ordinal) &&
            (key.EndsWith("_MIN", StringComparison.Ordinal) || key.EndsWith("_MAX", StringComparison.Ordinal)))
            ValidateLimits(StationConfigurationFields.ReadEnvironment(document, process), key, value);
    }

    internal static void ValidateFinalLimits(JsonObject document) =>
        ValidateLimits(StationConfigurationFields.ReadEnvironment(document, "Device"), "", null);

    private static void ValidateScalar(string key, string? value)
    {
        if (value is null) return;
        switch (key)
        {
            case "SKYROOF_RECORDING_RETENTION_DAYS":
            case "SKYROOF_AUTO_QSO_RETENTION_DAYS":
            case "SKYROOF_TELEMETRY_RETENTION_DAYS":
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int days) || days < 0 ||
                    days > (DateTime.UtcNow - DateTime.MinValue).TotalDays)
                    throw new InvalidDataException("Retention days must be a non-negative integer (0 = retain all).");
                break;
            case "SKYROOF_TX_CTCSS_TENTHS":
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int tone) ||
                    !SkyRoof.Remote.Ipc.CtcssTonePolicy.Valid(tone))
                    throw new InvalidDataException("Enter a supported CTCSS tone in tenths of Hz (670 = 67.0 Hz, 0 = off).");
                break;
            case "SKYROOF_ICOM_LAN_MODEL":
                if (value.Trim().ToUpperInvariant() is not ("AUTO" or "IC-705" or "IC-9700" or "IC-905"))
                    throw new InvalidDataException("Icom LAN model must be Auto, IC-705, IC-9700 or IC-905.");
                break;
            case "SKYROOF_ICOM_SPLIT_RX_VFO":
                if (value.Trim().ToUpperInvariant() is not ("A" or "B" or "AUTO"))
                    throw new InvalidDataException("Split RX VFO must be Auto, A or B.");
                break;
            case "SKYROOF_ROTATOR_AZ_OFFSET_DEG":
            case "SKYROOF_ROTATOR_EL_OFFSET_DEG":
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double correction) ||
                    !double.IsFinite(correction) || Math.Abs(correction) >
                    (key == "SKYROOF_ROTATOR_AZ_OFFSET_DEG" ? 450 : 180))
                    throw new InvalidDataException("Enter a finite signed calibration offset in degrees.");
                break;
            case "SKYROOF_CAT_DIALECT":
                if (value.ToLowerInvariant() is not ("skycat" or "rigctld" or "rigctld-split" or "icom-lan-satellite"))
                    throw new InvalidDataException("Unknown CAT dialect.");
                break;
            case "SKYROOF_ROTATOR_DIALECT":
                if (value is not ("rotctld" or "rc3040s-lan"))
                    throw new InvalidDataException("Rotator dialect must be rotctld or rc3040s-lan.");
                break;
            case "SKYROOF_ROTATOR_PARK_PROFILE":
                if (value is not ("standard" or "rc3040s-settled"))
                    throw new InvalidDataException("PARK profile must be standard or rc3040s-settled.");
                break;
            case "SKYROOF_ICOM_LAN_RX_RATE":
            case "SKYROOF_ICOM_LAN_TX_RATE":
                if (value is not ("0" or "8000" or "11025" or "12000" or "16000" or "22050" or "32000" or "44100" or "48000"))
                    throw new InvalidDataException("Select a supported Icom preferred sample rate (0 = automatic).");
                break;
            case "SKYROOF_ICOM_LAN_RX_CODEC":
                if (value is not ("1" or "2" or "4"))
                    throw new InvalidDataException("Icom RX codec must be 1, 2 or 4.");
                break;
            case "SKYROOF_TX_AUDIO_GAIN":
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double gain) ||
                    !double.IsFinite(gain) || gain is < 0 or > 1)
                    throw new InvalidDataException("TX audio gain must be between 0 and 1.");
                break;
            case "SKYROOF_AFC_IF_CHANNEL":
                if (!value.Equals("left", StringComparison.OrdinalIgnoreCase) &&
                    !value.Equals("right", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("IF channel must be left or right.");
                break;
            case "SKYROOF_ROTATOR_OPTIMIZE_PATH":
            case "SKYROOF_AFC_IF_LOOPBACK":
            case "SKYROOF_ICOM_LAN_RF_SCOPE":
                if (!bool.TryParse(value, out _))
                    throw new InvalidDataException("Use true or false.");
                break;
        }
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
