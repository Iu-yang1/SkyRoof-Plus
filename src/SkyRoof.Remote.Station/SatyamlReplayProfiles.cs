using System.Globalization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

/// <summary>Convert only SatYAML link formats implemented by the production modem.
/// Data sink names are not proof that SkyRoof implements the upstream telemetry parser.</summary>
internal static class SatyamlReplayProfiles
{
    internal static CatalogTelemetryProfile? Resolve(GrSatsInfo p)
    {
        if (p.frequency_hz is not > 0 || p.baudrate is not (> 0 and < 24000)) return null;
        string mode = (p.modulation ?? "").Trim().ToUpperInvariant();
        string raw = (p.framing ?? "").Trim();
        string modulation = mode switch
        {
            "BPSK" or "DBPSK" or "BPSK MANCHESTER" or "DBPSK MANCHESTER" => "BPSK",
            "AFSK" or "FSK" or "GFSK" or "GMSK" or "QPSK" => mode,
            _ => ""
        };
        string framing = raw.ToUpperInvariant() switch
        {
            "AX.25" or "AX.25 G3RUH" or "AX25G3RUH" => "AX25G3RUH",
            "AX100 ASM+GOLAY" => "AX100ASM",
            "AX100 REED SOLOMON" => "AX100RS",
            "AO-40 FEC" => "AO40FEC",
            "CCSDS UNCODED" or "CCSDS REED-SOLOMON" or "CCSDS CONCATENATED" or "CCSDS CONCATENATED DUAL" => "CCSDS",
            "USP" => "USP",
            "GEOSCAN" => "GEOSCAN",
            _ => ""
        };
        if (modulation.Length == 0 || framing.Length == 0) return null;
        if (framing == "CCSDS" && p.frame_size is not > 0) return null;
        if (framing == "AX100ASM" && string.Equals(p.scrambler, "none", StringComparison.OrdinalIgnoreCase)) return null;
        // Mirror the live resolver: unspecified PSK precoding stays auto;
        // AO-40 defaults to differential, CCSDS to coherent.
        string differentialMode = modulation is "BPSK" or "QPSK"
            ? p.precoding is not null
                ? p.precoding.Contains("differential", StringComparison.OrdinalIgnoreCase) ? "differential" : "coherent"
                : mode.StartsWith("DBPSK", StringComparison.Ordinal) || framing == "AO40FEC" ? "differential" : framing == "CCSDS" ? "coherent" : "auto"
            : "auto";
        return new CatalogTelemetryProfile
        {
            Source = "gr-satellites SatYAML / link decoder",
            Modulation = modulation, Framing = framing, Baud = p.baudrate.Value,
            DeviationHz = modulation == "AFSK" ? 500 : modulation == "GMSK" ? 0 : p.deviation ?? 0, AfCarrierHz = modulation == "AFSK" ? 1700 : p.af_carrier ?? 0,
            Manchester = mode.Contains("MANCHESTER"), DifferentialMode = differentialMode,
            FrameSize = p.frame_size ?? 0, RsInterleaving = p.rs_interleaving ?? 0, RsBasis = p.rs_basis ?? "",
            RsMode = framing == "CCSDS" ? raw.Contains("Uncoded", StringComparison.OrdinalIgnoreCase) ? "off" : "on" : "",
            Convolutional = raw.Contains("Concatenated", StringComparison.OrdinalIgnoreCase) ? p.convolutional ?? "CCSDS" : "",
            ScramblerMode = p.scrambler is null ? "" : p.scrambler.Equals("none", StringComparison.OrdinalIgnoreCase) ? "off" : "on"
        };
    }

    internal static string Id(int norad, GrSatsInfo info) =>
        "satyaml:" + norad.ToString(CultureInfo.InvariantCulture) + ":" + info.frequency_hz + ":" + info.transmitter_name;

    internal static IEnumerable<CatalogSatellite> Build(SatyamlDb db)
    {
        foreach (var group in db.Entries.GroupBy(x => x.Norad))
        {
            var sat = new CatalogSatellite { Norad = group.Key, SatelliteId = "satyaml:" + group.Key,
                Name = group.First().Info.satellite_name ?? "NORAD " + group.Key };
            foreach (var (_, info) in group)
            {
                var profile = Resolve(info);
                if (profile is null || info.frequency_hz is not double frequency) continue;
                sat.Transmitters.Add(new CatalogTransmitter
                {
                    Id = Id(group.Key, info), Description = info.transmitter_name ?? profile.Modulation,
                    Mode = profile.Modulation, Status = "SatYAML / activity not verified", Telemetry = profile,
                    Link = new RadioLinkProfile { DownlinkLowHz = frequency }
                });
            }
            if (sat.Transmitters.Count > 0) yield return sat;
        }
    }

    internal static void Merge(List<CatalogSatellite> entries, IEnumerable<CatalogSatellite> imported)
    {
        foreach (var satellite in imported)
        {
            var target = entries.FirstOrDefault(s => s.Norad == satellite.Norad);
            if (target is null) { entries.Add(satellite); continue; }
            foreach (var tx in satellite.Transmitters)
            {
                if (tx.Telemetry is not { } profile || tx.Link is null) continue;
                if (target.Transmitters.Any(t => t.Link is not null &&
                    Math.Abs(t.Link.DownlinkLowHz - tx.Link.DownlinkLowHz) <= 5000 &&
                    t.Telemetry is { } p && p.Modulation == profile.Modulation &&
                    p.Framing == profile.Framing && Math.Abs(p.Baud - profile.Baud) < 1)) continue;
                target.Transmitters.Add(tx);
            }
        }
    }
}
