using System.IO.Compression;
using System.Text.Json;

namespace SkyRoof.Remote.Station;

internal static class CatalogSatyamlFetcher
{
    internal static async Task<CatalogCacheSatellite[]> FetchAsync(HttpClient http, Uri url, CancellationToken token)
    {
        string root = Path.Combine(Path.GetTempPath(), "skyroof-satyaml-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var download = await http.GetStreamAsync(url, token);
            string zipPath = Path.Combine(root, "upstream.zip");
            await using (var file = File.Create(zipPath)) await download.CopyToAsync(file, token);
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in zip.Entries.Where(e => e.FullName.Contains("/python/satyaml/", StringComparison.Ordinal) &&
                    e.Name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)))
                {
                    token.ThrowIfCancellationRequested();
                    entry.ExtractToFile(Path.Combine(root, entry.Name), true);
                }
            }
            var db = SatyamlDb.Load(root) ?? throw new InvalidDataException("No SatYAML directory.");
            var rows = db.Entries.ToArray();
            var mapped = rows.Where(x => SatyamlReplayProfiles.Resolve(x.Info) is not null).ToArray();
            Serilog.Log.Information("SatYAML link coverage: {Supported}/{Total} transmitter rows; {Satellites} supported NORAD IDs",
                mapped.Length, rows.Length, mapped.Select(x => x.Norad).Distinct().Count());
            return mapped.GroupBy(x => x.Norad).Select(g => new CatalogCacheSatellite
            {
                SatelliteId = "satyaml:" + g.Key, Norad = g.Key, Name = g.First().Info.satellite_name ?? "NORAD " + g.Key,
                Transmitters = g.Select(x => new CatalogCacheTransmitter
                {
                    Id = SatyamlReplayProfiles.Id(g.Key, x.Info), Description = x.Info.transmitter_name ?? "",
                    DownlinkLow = x.Info.frequency_hz, Mode = x.Info.modulation, Status = "SatYAML / activity not verified",
                    GrSats = JsonSerializer.SerializeToElement(x.Info)
                }).DistinctBy(t => t.Id).ToArray()
            }).ToArray();
        }
        finally { Directory.Delete(root, true); }
    }
}
