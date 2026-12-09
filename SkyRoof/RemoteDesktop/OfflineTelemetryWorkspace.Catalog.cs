using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private async Task SearchAsync()
    {
        await RefreshPresetCatalogAsync(force: true);
        ApplySatelliteFilter(_query.Text.Trim());
        if (_preset.Items.Count == 2)
        {
            _preset.SelectedIndex = 1;
            SelectSatellite();
        }
        _status.Text = $"{Math.Max(0, _preset.Items.Count - 1)} {RemoteUi.Text("satellites")}";
    }

    private void SelectSatellite()
    {
        string name = _preset.Text;
        FillTransmitters(name);
        if (_catalog.Items.Count == 1)
        {
            _catalog.SelectedIndex = 0;
            LoadCatalogProfile();
        }
        else
        {
            _profile = new TelemetryRxConfiguration { Input = "iq-cf32", DecodeMedia = true };
            _catalog.SelectedIndex = -1;
            RefreshProfileSummary();
            if (_catalog.Items.Count > 1) _status.Text = RemoteUi.Text("Select a matching transmitter");
        }
    }

    private void FillTransmitters(string name)
    {
        _catalog.BeginUpdate();
        try
        {
            _catalog.Items.Clear();
            if (_satellitePresets.TryGetValue(name, out var choices))
                _catalog.Items.AddRange(choices.ToArray());
            _catalog.SelectedIndex = -1;
        }
        finally { _catalog.EndUpdate(); }
    }

    private void ApplySatelliteFilter(string query)
    {
        var profile = CurrentProfile();
        string previous = _preset.Text;
        _preset.BeginUpdate();
        try
        {
            _preset.Items.Clear();
            _preset.Items.Add(RemoteUi.Text("Select satellite"));
            _preset.Items.AddRange(_satellitePresets.Where(pair =>
                pair.Key.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                pair.Value.Any(c => c.Satellite.Norad.ToString(System.Globalization.CultureInfo.InvariantCulture) == query))
                .Select(p => p.Key).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray());
            if (query.Length > 0 && !_preset.Items.Cast<string>().Skip(1).Any(key => _satellitePresets[key].Any(c => c.Satellite.Norad == profile.NoradId)))
                profile = new TelemetryRxConfiguration { Input = "iq-cf32", DecodeMedia = true };
            SetProfile(profile);
            if (profile.NoradId == 0 && _preset.Items.Contains(previous))
            {
                _preset.SelectedItem = previous;
                FillTransmitters(previous);
            }
        }
        finally { _preset.EndUpdate(); }
    }

    private void RebuildSatellitePresets(IEnumerable<CatalogSatellite> satellites)
    {
        _satellitePresets.Clear();
        foreach (var group in satellites.Where(s => s.Norad > 0).GroupBy(s => s.Norad))
        {
            string name = BuiltInPresets.FirstOrDefault(n => Preset(n).NoradId == group.Key)
                ?? $"{group.First().Name} · {group.Key}";
            var choices = group.SelectMany(s => s.Transmitters.Where(t => t.Telemetry is not null)
                .Select(t => new CatalogChoice(s, t))).DistinctBy(c => c.Transmitter.Id).ToList();
            if (choices.Count > 0) _satellitePresets[name] = choices;
        }
        foreach (string name in BuiltInPresets)
        {
            var p = Preset(name);
            if (_satellitePresets.ContainsKey(name)) continue;
            var satellite = new CatalogSatellite { SatelliteId = "builtin:" + name, Name = name, Norad = p.NoradId };
            var tx = new CatalogTransmitter
            {
                Id = "builtin:" + name, Description = $"{p.Modulation} {p.Baud:G} Bd {p.Framing}",
                Link = new RadioLinkProfile { DownlinkLowHz = p.DownlinkHz },
                Telemetry = new CatalogTelemetryProfile
                {
                    Source = "Built-in", Modulation = p.Modulation, Framing = p.Framing, Baud = p.Baud,
                    DeviationHz = p.DeviationHz, DifferentialMode = p.DifferentialMode, Manchester = p.Manchester,
                    AfCarrierHz = p.AfCarrierHz, DecoderProtocol = p.DecoderProtocol
                }
            };
            satellite.Transmitters.Add(tx);
            _satellitePresets[name] = [new(satellite, tx)];
        }
        ApplySatelliteFilter(_query.Text.Trim());
    }

    private void LoadCatalogProfile()
    {
        if (_catalog.SelectedItem is not CatalogChoice choice || choice.Transmitter.Telemetry is null) return;
        SetProfile(CatalogConfig(choice));
    }

    private static TelemetryRxConfiguration CatalogConfig(CatalogChoice choice)
    {
        var p = choice.Transmitter.Telemetry ?? throw new InvalidOperationException("No decoder profile.");
        return new TelemetryRxConfiguration
        {
            Enabled = true, NoradId = choice.Satellite.Norad, Satellite = choice.Satellite.Name,
            Transmitter = CatalogDisplayName(choice.Transmitter), Input = "iq-cf32",
            Modulation = p.Modulation, Framing = p.Framing, Baud = p.Baud, DeviationHz = p.DeviationHz,
            DifferentialMode = p.DifferentialMode, Differential = p.DifferentialMode == "differential",
            Manchester = p.Manchester, DownlinkHz = choice.Transmitter.Link?.DownlinkLowHz ?? 0,
            AfCarrierHz = p.AfCarrierHz, Convolutional = p.Convolutional, FrameSize = p.FrameSize,
            RsInterleaving = p.RsInterleaving, RsBasis = p.RsBasis, RsMode = p.RsMode,
            ScramblerMode = p.ScramblerMode, DecoderProtocol = p.DecoderProtocol, DecodeMedia = true
        };
    }

    private async Task RefreshPresetCatalogAsync(bool force = false)
    {
        if (_disposed || _loadingPresets || (!force && DateTime.UtcNow - _presetsLoadedUtc < TimeSpan.FromMinutes(2))) return;
        _loadingPresets = true;
        _presetCount.Text = RemoteUi.Text("Loading telemetry presets...");
        try
        {
            var result = await _client.SearchCatalogAsync("@telemetry", _lifetime.Token);
            if (_disposed) return;
            RebuildSatellitePresets(result.Satellites);
            int count = _satellitePresets.Values.Sum(list => list.Count);
            _presetCount.Text = $"{_satellitePresets.Count} {RemoteUi.Text("satellites")} · {count} {RemoteUi.Text("decoder profiles")}";
            if (result.Satellites.Count > 0) _presetsLoadedUtc = DateTime.UtcNow;
        }
        catch (Exception error) when (error is RpcException or IOException or ArgumentException or InvalidOperationException or OperationCanceledException or JsonException)
        {
            if (!_disposed) _presetCount.Text = RemoteUi.Text("Catalog unavailable — retry presets") + ": " + error.Message;
        }
        finally { _loadingPresets = false; }
    }

    private static TelemetryRxConfiguration Preset(string name) => name switch
    {
        "UNNE-1B" => new() { Enabled = true, Satellite = name, NoradId = 101101, Input = "iq-cf32",
            Modulation = "FSK", Framing = "HADES", Baud = 200, DeviationHz = 820, DecoderProtocol = "unne1b", DownlinkHz = 436888000, DecodeMedia = true },
        "ARICA-2" => new() { Enabled = true, Satellite = name, NoradId = 68796, Input = "iq-cf32",
            Modulation = "GFSK", Framing = "AX25G3RUH", Baud = 4800, DeviationHz = 1200, DecodeMedia = true },
        "AO-73" => new() { Enabled = true, Satellite = "AO-73", NoradId = 39444, Input = "iq-cf32",
            Modulation = "BPSK", Framing = "AO40FEC", Baud = 1200, Differential = true, DifferentialMode = "differential" },
        _ => new() { Input = "iq-cf32", DecodeMedia = true }
    };

}
