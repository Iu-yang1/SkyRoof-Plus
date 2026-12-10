using System.Text.Json;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal static partial class CatalogTelemetryResolver
{
    internal static CatalogTelemetryProfile? Resolve(CatalogCacheSatellite satellite, CatalogCacheTransmitter tx)
    {
        if (tx.DownlinkLow is not > 0) return null;
        if (tx.Id.StartsWith("satyaml:", StringComparison.Ordinal) && tx.GrSats is { } yaml)
            return yaml.Deserialize<SkyRoof.GrSatsInfo>() is { } info ? SatyamlReplayProfiles.Resolve(info) : null;
        string rawMode = tx.Mode ?? tx.DownlinkMode ?? "";
        string manualMode = Modulation(Property(tx.Manual, "modulation") ?? "");
        string modulation = manualMode.Length > 0 ? manualMode : Modulation($"{Property(tx.GrSats, "modulation")} {rawMode} {tx.Description}");
        string framingText = Field(tx, "framing") ?? "";
        string framing = Framing(framingText.Length > 0 ? framingText : rawMode + " " + tx.Description);
        double baud = Number(Field(tx, "baudrate")) ?? Number(Text(tx.Baud)) ?? 0;
        double deviation = Number(Field(tx, "deviation")) ?? 0;
        bool unne = IsUnne(satellite, tx);
        string source = tx.Manual is { ValueKind: System.Text.Json.JsonValueKind.Object } ? "manual / catalog" :
            tx.GrSats is { ValueKind: System.Text.Json.JsonValueKind.Object } ? "SatYAML / catalog" : "SatNOGS";
        if (unne && (modulation is "BPSK" or "FSK") && !Contains(rawMode, "FM"))
        {
            if (manualMode.Length == 0) modulation = "FSK";
            if (Framing(Property(tx.Manual, "framing") ?? "").Length == 0) framing = "HADES";
            baud = Number(Property(tx.Manual, "baudrate")) ?? 200;
            deviation = Number(Property(tx.Manual, "deviation")) ?? 820;
            source = "UNNE-1B verified protocol / " + source;
        }
        if (satellite.Norad == 39444 && Math.Abs(tx.DownlinkLow.Value - 145935000) <= 5000 &&
            modulation == "BPSK" && Field(tx, "framing") is null && framing.Length == 0)
        {
            framing = "AO40FEC";
            if (baud <= 0) baud = 1200;
            source = "AO-73 beacon / " + source;
        }
        if (modulation.Length == 0 || framing.Length == 0 || baud <= 0 || baud >= 24000) return null;
        string precoding = Field(tx, "precoding") ?? "";
        var result = new CatalogTelemetryProfile
        {
            Source = source, Modulation = modulation, Framing = framing, Baud = baud,
            DeviationHz = modulation == "AFSK" ? 500 : modulation == "GMSK" ? 0 : deviation,
            AfCarrierHz = modulation == "AFSK" ? 1700 : 0,
            DifferentialMode = modulation is "BPSK" or "QPSK" ? (precoding.Length > 0 ? Contains(precoding, "differential") ? "differential" : "coherent" :
                framing == "AO40FEC" ? "differential" : framing == "CCSDS" ? "coherent" : "auto") : "auto",
            Manchester = Contains(Field(tx, "modulation") ?? rawMode, "Manchester"),
            DecoderProtocol = unne && framing == "HADES" ? "unne1b" : ""
        };
        if (framing == "CCSDS") ApplyCcsds(tx, framingText, result);
        return result;
    }

    private static bool IsUnne(CatalogCacheSatellite satellite, CatalogCacheTransmitter tx) =>
        tx.DownlinkLow == 436888000 &&
        (satellite.Norad == 101101 || satellite.Norad == 98205 ||
            Contains(satellite.Name, "UNNE-1B") || Contains(satellite.Name, "HADES-E2"));

    private static void ApplyCcsds(CatalogCacheTransmitter tx, string framing, CatalogTelemetryProfile profile)
    {
        profile.RsBasis = Field(tx, "rs_basis") ?? "";
        profile.FrameSize = (int)(Number(Field(tx, "frame_size")) ?? 0);
        profile.RsInterleaving = (int)(Number(Field(tx, "rs_interleaving")) ?? 0);
        profile.Convolutional = Contains(framing, "concatenated") ? Field(tx, "convolutional") ?? "CCSDS" : "";
        profile.RsMode = Contains(framing, "uncoded") ? "off" : "on";
        string? scrambler = Field(tx, "scrambler");
        profile.ScramblerMode = scrambler is null ? "" : Contains(scrambler, "none") ? "off" : "on";
    }
}
