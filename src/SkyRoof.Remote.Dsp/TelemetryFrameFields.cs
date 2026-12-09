using System.Text.Json;
using SkyRoof.Remote.Ipc;
using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Deframing;
using VE3NEA.SkyTlm.Telemetry;

namespace SkyRoof.Remote.Dsp;

/// <summary>Use the same data-driven definitions and protocol headers as TelemetryPanel.
/// CRC-invalid frames remain raw evidence, never interpreted as verified engineering values.</summary>
internal sealed record TelemetryParsedField(string Name, string Value);
internal sealed record TelemetryPayloadResult(string Status, TelemetryParsedField[] Fields);

internal static class TelemetryFrameFields
{
    // Field availability is not a claim of full packet coverage.
    internal static TelemetryPayloadResult Read(TelemetryRxConfiguration config, Frame frame, bool inner)
    {
        if (frame.CrcValid == false) return new("crc-failed", []);
        try
        {
            var fields = Describe(config, frame, inner).Select(f => new TelemetryParsedField(f.Name, f.Value)).ToArray();
            return new(fields.Length > 0 ? "fields-available" : "unparsed", fields);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or FormatException or
            NotSupportedException or OverflowException or IOException or UnauthorizedAccessException or JsonException)
        {
            Serilog.Log.Warning(error, "Telemetry payload interpretation failed for NORAD {Norad} ({Framing})", config.NoradId, frame.Framing);
            return new("parser-error", []);
        }
    }

    private static readonly Lazy<TelemetryRegistry> Registry = new(CreateRegistry);

    private static TelemetryRegistry CreateRegistry()
    {
#if SKYROOF_REMOTE_DSP
        string? path = Environment.GetEnvironmentVariable("SKYROOF_TELEMETRY_REGISTRY");
        return string.IsNullOrWhiteSpace(path) ? new TelemetryRegistry() : new TelemetryRegistry(path);
#else
        return new TelemetryRegistry(Path.Combine(VE3NEA.Utils.GetUserDataFolder(), "TelemetryRegistry"));
#endif
    }

    internal static IEnumerable<(string Name, string Value)> Describe(TelemetryRxConfiguration config, Frame frame, bool inner)
    {
        if (frame.CrcValid == false) yield break;
        if (inner)
        {
            foreach (var field in AsrtuTmShortKissTransport.DescribeSpacePacket(frame.Bytes)) yield return field;
            yield break;
        }

        if (frame.Framing is Framing.AX25G3RUH or Framing.GEOSCAN &&
            Ax25Address.Describe(frame.Bytes) is { } address) yield return ("AX.25 address", address);

        IEnumerable<(string Name, string Value)> header = frame.Framing switch
        {
            Framing.GEOSCAN => GeoscanHeader.Describe(frame.Bytes),
            Framing.CCSDS when config.NoradId == Asrtu1Header.NoradId => Asrtu1Header.Describe(frame.Bytes),
            Framing.AO40FEC when config.NoradId == 39444 => Funcube1Telemetry.Describe(frame.Bytes),
            Framing.HADES when TelemetryModem.IsUnne(config) => Unne1bTelemetry.Describe(frame.Bytes),
            _ => []
        };
        foreach (var field in header) yield return field;

        // UNNE's dedicated engineering parser must not be mixed with a
        // generic HADES-SA definition, which has a different packet layout.
        if (frame.Framing == Framing.HADES && TelemetryModem.IsUnne(config)) yield break;
        var def = Registry.Value.ForNorad(config.NoradId) ??
            (frame.Framing == Framing.USP ? Registry.Value.ById("usp") : null);
        if (def is not null && TelemetryParser.Parse(def, frame.Bytes) is { } record)
            foreach (var field in record.Fields)
                yield return (field.Name, field.Value + (field.Units.Length > 0 ? " " + field.Units : ""));
    }
}
