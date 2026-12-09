using System.Text.Json;
using Google.Protobuf;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private TelemetryRxConfiguration CurrentProfile() => _profile.Clone();

    private void SetProfile(TelemetryRxConfiguration config, bool clearCatalog = false)
    {
        {
            config.Input = "iq-cf32";
            config.KissPort = 0;
            config.UploadSatnogs = false;
            _profile = config.Clone();
            string? name = _satellitePresets.FirstOrDefault(pair => pair.Value.Any(c => c.Satellite.Norad == config.NoradId)).Key;
            if (name is not null && !_preset.Items.Contains(name)) _preset.Items.Add(name);
            _preset.SelectedItem = name;
            if (_preset.SelectedIndex < 0) _preset.SelectedIndex = 0;
            FillTransmitters(name ?? "");
            for (int i = 0; i < _catalog.Items.Count; i++)
            {
                var p = CatalogConfig((CatalogChoice)_catalog.Items[i]);
                if (p.Modulation == config.Modulation && p.Framing == config.Framing && p.Baud == config.Baud &&
                    p.DecoderProtocol == config.DecoderProtocol &&
                    (config.DownlinkHz == 0 || p.DownlinkHz == config.DownlinkHz) &&
                    (config.Transmitter.Length == 0 || p.Transmitter == config.Transmitter))
                { _catalog.SelectedIndex = i; break; }
            }
        }
        RefreshProfileSummary();
    }

    private void RefreshProfileSummary()
    {
        var config = CurrentProfile();
        _profileSummary.Text = config.NoradId > 0
            ? $"{config.Satellite} · NORAD {config.NoradId} · {config.Modulation} / {config.Framing} · {config.Baud:G} Bd" +
                (config.Transmitter.Length > 0 ? $" · {config.Transmitter}" : "")
            : "Choose a satellite or preset";
        if (config.PayloadDefinitionJson.Length > 0) _profileSummary.Text += " · " + RemoteUi.Text("Custom payload definition");
        RefreshCommands();
    }

    private async Task InferProfileAsync(ReplayRecordingInfo info, CancellationToken token)
    {
        // A recording can span several satellites. Never silently select the first catalogue entry.
        string name = Path.GetFileName(_source.Text);
        int[] ids = [];
        string? transmitterId = null;
        string? transmitterName = null;
        bool ambiguousTransmitter = false;
        if (!string.IsNullOrWhiteSpace(info.MetadataJson))
        {
            using var metadata = JsonDocument.Parse(info.MetadataJson);
            if (metadata.RootElement.TryGetProperty("events", out var events) && events.ValueKind == JsonValueKind.Array)
            {
                var selections = events.EnumerateArray().Where(e => e.TryGetProperty("noradId", out var n) &&
                    n.ValueKind == JsonValueKind.Number && n.GetInt32() > 0).ToArray();
                ids = selections.Select(e => e.GetProperty("noradId").GetInt32()).Distinct().ToArray();
                var txEvents = events.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).ToArray();
                var txIds = txEvents.Select(e => ReadText(e, "transmitterId")).OfType<string>().Where(x => x.Length > 0).Distinct().ToArray();
                var names = txEvents.Select(e => ReadText(e, "transmitter")).OfType<string>().Where(x => x.Length > 0).Distinct().ToArray();
                if (txIds.Length == 1) transmitterId = txIds[0];
                if (names.Length == 1) transmitterName = names[0];
                ambiguousTransmitter = txIds.Length > 1 || (txIds.Length == 0 && names.Length > 1);
            }
        }
        if (ambiguousTransmitter) { _status.Text = "Select a matching transmitter"; return; }
        if (ids.Length > 1) { _status.Text = "Multiple satellites in recording; choose a decoder"; return; }
        string? presetName = BuiltInPresets.FirstOrDefault(p =>
            ids.Length == 1 ? Preset(p).NoradId == ids[0] : name.Contains(p, StringComparison.OrdinalIgnoreCase));
        if (ids.Length == 1)
        {
            _query.Text = ids[0].ToString(System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                await RefreshPresetCatalogAsync();
                var matches = await _client.SearchCatalogAsync("@telemetry:" + ids[0], token);
                var candidates = matches.Satellites.Where(s => s.Norad == ids[0]).SelectMany(s => s.Transmitters.Where(t => t.Telemetry is not null).Select(t => new CatalogChoice(s, t))).ToArray();
                var exact = candidates.Where(c => transmitterId is not null
                    ? string.Equals(c.Transmitter.Id, transmitterId, StringComparison.OrdinalIgnoreCase)
                    : transmitterName is not null && string.Equals(c.Transmitter.Description, transmitterName, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (CurrentProfile().NoradId > 0) return;
                if (exact.Length == 1 || (transmitterId is null && transmitterName is null && candidates.Length == 1))
                {
                    SetProfile(CatalogConfig(exact.Length == 1 ? exact[0] : candidates[0]));
                    _status.Text = "Decoder selected from recording metadata";
                    return;
                }
                if (candidates.Length > 0 && (transmitterId is not null || transmitterName is not null || candidates.Length > 1))
                {
                    string? group = _satellitePresets.FirstOrDefault(p => p.Value.Any(c => c.Satellite.Norad == ids[0])).Key;
                    if (group is not null) { if (!_preset.Items.Contains(group)) _preset.Items.Add(group); _preset.SelectedItem = group; FillTransmitters(group); }
                    _status.Text = "Select a matching transmitter"; return;
                }
            }
            catch (Grpc.Core.RpcException e) when (!token.IsCancellationRequested)
            { _status.Text = e.Status.Detail; }
        }
        token.ThrowIfCancellationRequested();
        if (presetName is not null && CurrentProfile().NoradId <= 0)
        {
            var builtin = Preset(presetName);
            if (_satellitePresets.TryGetValue(presetName, out var choices))
            {
                var compatible = choices.Select(CatalogConfig).Where(p => p.Modulation == builtin.Modulation &&
                    p.Framing == builtin.Framing && p.Baud == builtin.Baud &&
                    (builtin.DownlinkHz == 0 || p.DownlinkHz == builtin.DownlinkHz)).ToArray();
                if (compatible.Length == 1) builtin = compatible[0];
            }
            SetProfile(builtin, clearCatalog: true);
            _status.Text = ids.Length == 1 ? "Decoder selected from recording metadata" : "Preset suggested from recording filename; verify frequency";
        }
    }

    private static string? ReadText(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private Task SelectPayloadDefinitionAsync()
    {
        var config = CurrentProfile();
        using var library = new ReplayDefinitionLibraryForm(config.NoradId > 0 ? config.NoradId : null);
        if (library.ShowDialog(this) == DialogResult.OK)
        {
            config.PayloadDefinitionJson = library.SelectedDefinition is { } path ? File.ReadAllText(path) : "";
            config.PayloadProtocolVersion = config.PayloadDefinitionJson.Length > 0
                ? SkyRoof.Remote.Dsp.TelemetryPayloadRoute.Parse(config.PayloadDefinitionJson).Version ?? "" : "";
            SetProfile(config, clearCatalog: true);
        }
        return Task.CompletedTask;
    }

    private Task EditProfileAsync()
    {
        var config = CurrentProfile();
        using var dialog = new RemoteLocalizedForm { Text = "Edit decoder", Width = 570, Height = 550, StartPosition = FormStartPosition.CenterParent };
        var name = new TextBox { Text = config.Satellite, Dock = DockStyle.Fill };
        var norad = Number(0, int.MaxValue, Math.Max(0, config.NoradId));
        var modulation = EditableChoice(config.Modulation, "BPSK", "QPSK", "AFSK", "FSK", "GFSK", "GMSK");
        var framing = EditableChoice(config.Framing, "AO40FEC", "AX25G3RUH", "AX100ASM", "AX100RS", "CCSDS", "USP", "GEOSCAN", "HADES");
        var baud = Number(0, 10000000, (decimal)Math.Clamp(config.Baud, 0, 10000000), 1);
        var deviation = Number(0, 10000000, (decimal)Math.Clamp(config.DeviationHz, 0, 10000000), 1);
        var protocol = EditableChoice(config.DecoderProtocol, "", "unne1b");
        var precoding = EditableChoice(config.DifferentialMode, "auto", "coherent", "differential");
        var media = new CheckBox { Text = "Decode media", Checked = config.DecodeMedia, AutoSize = true };
        var sstv = new CheckBox { Text = "Decode SSTV", Checked = config.DecodeSstv, AutoSize = true };
        var sstvOnly = new CheckBox { Text = "SSTV only", Checked = config.SstvOnly, AutoSize = true };
        var manchester = new CheckBox { Text = "Manchester", Checked = config.Manchester, AutoSize = true };
        var apply = new Button { Text = "Apply", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true, Padding = new Padding(12) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Add(string label, Control value)
        {
            int row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(LabelFor(label), 0, row);
            value.Dock = DockStyle.Top;
            table.Controls.Add(value, 1, row);
        }
        Add("Satellite", name); Add("NORAD", norad); Add("Modulation", modulation); Add("Framing", framing);
        Add("Baud", baud); Add("Deviation Hz", deviation); Add("Decoder protocol", protocol); Add("Precoding", precoding);
        Add("Media products", Row(media, sstv, sstvOnly, manchester)); Add("", Row(apply, cancel));
        dialog.Controls.Add(table); dialog.AcceptButton = apply; dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            config.Satellite = name.Text.Trim();
            config.NoradId = (int)norad.Value;
            config.Modulation = modulation.Text;
            config.Framing = framing.Text;
            config.Baud = (double)baud.Value;
            config.DeviationHz = (double)deviation.Value;
            config.DecoderProtocol = protocol.Text;
            config.DifferentialMode = precoding.Text;
            config.Differential = precoding.Text == "differential";
            config.DecodeMedia = media.Checked;
            config.DecodeSstv = sstv.Checked;
            config.SstvOnly = sstv.Checked && sstvOnly.Checked;
            config.Manchester = manchester.Checked;
            SetProfile(config, clearCatalog: true);
        }
        return Task.CompletedTask;
    }

    private static ComboBox EditableChoice(string value, params string[] choices)
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 160 };
        box.Items.AddRange(choices);
        box.Text = value;
        return box;
    }
}
