using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

/// <summary>Independent receive-only recording workspace. The station client is
/// shared, but its live radio/modem methods are never called by this control.</summary>
internal sealed partial class OfflineTelemetryWorkspace : UserControl
{
    private readonly IOfflineReplayClient _client;
    private readonly bool _localFiles;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer _spectrumTimer = new() { Interval = 16 };
    private CancellationTokenSource? _operation;
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly TextBox _source = new() { Width = 380, ReadOnly = true };
    private readonly ComboBox _format = Choice("wave", "real-if", "sigmf", "cf32", "cs16", "cu8");
    private readonly NumericUpDown _rate = Number(1, int.MaxValue, 48000);
    private readonly CheckBox _swap = new() { Text = "Swap IQ", AutoSize = true };
    private readonly CheckBox _bigEndian = new() { Text = "Big endian", AutoSize = true };
    private readonly CheckBox _conjugate = new() { Text = "Conjugate IQ", AutoSize = true };
    private readonly ComboBox _stationFiles = new() { Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _query = new() { Width = 130 };
    private readonly ComboBox _catalog = new() { Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
    private static readonly string[] BuiltInPresets = ["AO-73", "UNNE-1B", "ARICA-2"];
    private readonly ComboBox _preset = Choice("Select satellite", "AO-73", "UNNE-1B", "ARICA-2");
    private readonly Dictionary<string, List<CatalogChoice>> _satellitePresets = new(StringComparer.Ordinal);
    private readonly Label _presetCount = new() { AutoSize = true };
    private bool _loadingPresets;
    private DateTime _presetsLoadedUtc;
    private readonly CheckBox _followPlayback = new() { Text = "Follow playback", Checked = true, AutoSize = true };
    private readonly Label _profileSummary = new() { AutoSize = true, Text = "Choose a satellite or preset" };
    private readonly Label _recordingSummary = new() { AutoSize = true, Text = "Open a recording to begin" };
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly Button _start = new() { Text = "Start decoding", AutoSize = true, MinimumSize = new Size(120, 32) };
    private readonly Button _pause = new() { Text = "Pause", AutoSize = true };
    private readonly Button _resume = new() { Text = "Resume", AutoSize = true };
    private readonly Button _stop = new() { Text = "Stop", AutoSize = true };
    private readonly Button _cancel = new() { Text = "Cancel operation", AutoSize = true };
    private ReplayJob? _currentJob;
    private bool _inspecting;
    private TelemetryRxConfiguration _profile = new();
    private readonly NumericUpDown _first = Number(0, 1_000_000_000, 0, 3);
    private readonly NumericUpDown _end = Number(0, 1_000_000_000, 0, 3);
    private readonly NumericUpDown _afcSearch = Number(0, 10000000, 0, 1);
    private readonly NumericUpDown _afcConfidence = Number(1, 100, 8, 1);
    private readonly NumericUpDown _offset = Number(-1_000_000_000, 1_000_000_000, 0, 1);
    private readonly NumericUpDown _bandwidth = Number(0, 48000, 0, 1);
    private readonly ComboBox _speed = Choice("1", "2", "4", "8", "MAX");
    private readonly TextBox _utc = new() { Width = 220 };
    private readonly TextBox _batchOffsets = new() { Width = 160, PlaceholderText = "-800,0,800" };
    private readonly ReplayWaterfallView _waterfall = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(12, 20, 34) };
    private readonly ComboBox _history = new() { Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ListView _frames = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
    private readonly TextBox _frameDetails = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both };
    private readonly ComboBox _products = new() { Width = 400, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ProgressBar _progress = new() { Width = 300, Maximum = 1000 };
    private string _file = "", _recordingId = "", _attempt = "", _metadataJson = "";
    private long _frameCursor, _productCursor;
    private string[] _batchIds = [];
    private ReplayRecordingInfo? _info;
    private bool _polling, _disposed;

    internal OfflineTelemetryWorkspace(IOfflineReplayClient client, bool localFiles = false)
    {
        _client = client;
        _localFiles = localFiles;
        Dock = DockStyle.Fill;
        BuildWorkbench();
        RebuildSatellitePresets([]);
        SetProfile(new TelemetryRxConfiguration { Input = "iq-cf32", DecodeMedia = true });
        _preset.SelectionChangeCommitted += (_, _) =>
        {
            SelectSatellite();
        };
        _preset.Width = 205;
        _preset.DropDownWidth = 620;
        _preset.DropDown += async (_, _) => await RefreshPresetCatalogAsync();
        _catalog.SelectionChangeCommitted += (_, _) => LoadCatalogProfile();
        _stationFiles.SelectionChangeCommitted += async (_, _) =>
        {
            SelectStationRecording();
            await RunOperationAsync(InspectAsync);
        };
        _format.SelectedIndexChanged += (_, _) => InvalidateInspection();
        _rate.ValueChanged += (_, _) => InvalidateInspection();
        _swap.CheckedChanged += (_, _) => InvalidateInspection();
        _bigEndian.CheckedChanged += (_, _) => InvalidateInspection();
        _history.SelectionChangeCommitted += (_, _) => { if (_history.SelectedItem is JobChoice item) SelectAttempt(item.Job.AttemptId); };
        _frames.SelectedIndexChanged += (_, _) => ShowSelectedFrame();
        _offset.ValueChanged += (_, _) => { if (!_resettingTune) _autoTune.Checked = false; };
        _start.Click += async (_, _) => await RunOperationAsync(StartAsync);
        _pause.Click += async (_, _) => await ControlSafelyAsync("pause");
        _resume.Click += async (_, _) => await ControlSafelyAsync("resume");
        _stop.Click += async (_, _) => await ControlSafelyAsync("stop");
        _cancel.Click += (_, _) => _operation?.Cancel();
        RefreshCommands();
        _timer.Tick += async (_, _) => await PollAsync();
        _spectrumTimer.Tick += async (_, _) => { PresentSpectrum(); await PollSpectrumAsync(); };
        _followPlayback.CheckedChanged += (_, _) => RefreshVisibleSpectrum();
        VisibleChanged += async (_, _) =>
        {
            _spectrumTimer.Enabled = _timer.Enabled = IsHandleCreated && Visible && !_disposed;
            if (_timer.Enabled) await RefreshPresetCatalogAsync();
        };
        HandleCreated += async (_, _) =>
        {
            _spectrumTimer.Enabled = _timer.Enabled = Visible && !_disposed;
            if (_timer.Enabled) await RefreshPresetCatalogAsync();
        };
        HandleDestroyed += (_, _) => { _timer.Stop(); _spectrumTimer.Stop(); };
        RemoteUi.BindTree(this);
    }

    private static ComboBox Choice(params string[] items)
    {
        var box = new ComboBox { Width = 100, DropDownStyle = ComboBoxStyle.DropDownList };
        box.Items.AddRange(items);
        box.SelectedIndex = 0;
        return box;
    }

    private static NumericUpDown Number(decimal minimum, decimal maximum, decimal value, int digits = 0) =>
        new() { Minimum = minimum, Maximum = maximum, Value = value, DecimalPlaces = digits, Width = 100 };

    private static Label LabelFor(string text) => new() { Text = text, AutoSize = true, Padding = new Padding(0, 6, 0, 0) };

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        row.Controls.AddRange(controls);
        return row;
    }

    private Button ButtonFor(string text, Func<Task> action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception error) when (error is RpcException or IOException or UnauthorizedAccessException or
                ArgumentException or FormatException or JsonException or InvalidOperationException or OperationCanceledException)
            { if (!_disposed) _status.Text = error.Message; }
        };
        return button;
    }

    private async Task RunOperationAsync(Func<CancellationToken, Task> action)
    {
        if (_operation is not null) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _operation = operation;
        RefreshCommands();
        try { await action(operation.Token); }
        catch (Exception error) when (error is RpcException or IOException or UnauthorizedAccessException or
            ArgumentException or FormatException or JsonException or InvalidOperationException or OperationCanceledException)
        { if (!_disposed) _status.Text = RemoteUi.Status(error.Message); }
        finally { _operation = null; if (!_disposed) RefreshCommands(); }
    }

    private async Task ChooseFileAsync()
    {
        using var dialog = new OpenFileDialog { Multiselect = true, Filter = "IQ recordings|*.wav;*.rf64;*.sigmf-data;*.iq;*.cf32;*.cs16;*.cu8;*.raw;*.bin|All files|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _segmentsList.Items.Clear();
        if (dialog.FileNames.Length > 1)
        {
            await RunOperationAsync(token => ImportSegmentsAsync(dialog.FileNames, token));
            return;
        }
        await OpenRecordingAsync(dialog.FileName);
    }

    private async Task OpenRecordingAsync(string path)
    {
        if (_file != path) _recordingId = Guid.NewGuid().ToString("N");
        _file = path;
        _stationFiles.SelectedIndex = -1;
        ResetRecording(_file);
        string extension = Path.GetExtension(_file).ToLowerInvariant();
        _format.SelectedItem = _file.EndsWith(".if.wav", StringComparison.OrdinalIgnoreCase) ? "real-if" :
            extension == ".sigmf-data" ? "sigmf" : extension is ".wav" or ".rf64" ? "wave" :
            extension is ".cs16" or ".cu8" ? extension[1..] : "cf32";
        string sidecar = extension == ".sigmf-data" ? Path.ChangeExtension(_file, ".sigmf-meta") : _file + ".json";
        _metadataJson = File.Exists(sidecar) ? File.ReadAllText(sidecar) : "";
        if (_format.Text is "wave" or "real-if" || (_format.Text == "sigmf" && _metadataJson.Length > 0))
            await RunOperationAsync(InspectAsync);
        else
        {
            _tabs.SelectedIndex = 2;
            _status.Text = "Confirm recording format and sample rate, then inspect or start.";
        }
    }

    private async Task ChooseMetadataAsync()
    {
        using var dialog = new OpenFileDialog { Filter = "Recording metadata|*.json;*.sigmf-meta|All files|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _metadataJson = File.ReadAllText(dialog.FileName);
        InvalidateInspection();
        if (HasSource) await RunOperationAsync(InspectAsync);
    }

    private async Task ListFilesAsync()
    {
        var page = await _client.ListStationRecordingsAsync("", _lifetime.Token);
        string previous = _stationFiles.Text;
        _stationFiles.Items.Clear();
        foreach (var file in page.Files.Where(f => f.Finalized)) _stationFiles.Items.Add(file.Name);
        if (_stationFiles.Items.Contains(previous)) _stationFiles.SelectedItem = previous;
    }

    private void SelectStationRecording()
    {
        _segmentsList.Items.Clear();
        _file = ""; _recordingId = "";
        ResetRecording(_stationFiles.Text);
        _format.SelectedItem = _stationFiles.Text.EndsWith(".if.wav", StringComparison.OrdinalIgnoreCase) ? "real-if" : "wave";
    }

    private ReplayInput Input() => new()
    {
        RecordingId = _recordingId, StationRecording = _localFiles ? _file : _file.Length == 0 ? _stationFiles.Text : "",
        Format = _format.Text, SampleRate = (int)_rate.Value, SwapIq = _swap.Checked, BigEndian = _bigEndian.Checked, MetadataJson = _metadataJson
    };

    private async Task InspectAsync(CancellationToken token)
    {
        if (!HasSource) throw new InvalidOperationException("Open a recording to begin");
        var input = Input();
        bool infer = CurrentProfile().NoradId <= 0;
        _status.Text = "Inspecting recording...";
        if (!_localFiles && _file.Length > 0) await UploadAsync(input.RecordingId, token);
        var info = await _client.InspectReplayAsync(input, token);
        _inspecting = true;
        try
        {
            _recordingId = info.Input.RecordingId;
            _rate.Value = info.SampleRate;
            _first.Value = 0;
            _end.Value = Math.Min(_end.Maximum, (decimal)info.SampleCount / info.SampleRate);
            _utc.Text = "";
            if (!string.IsNullOrWhiteSpace(info.MetadataJson))
            {
                using var metadata = JsonDocument.Parse(info.MetadataJson);
                if (metadata.RootElement.TryGetProperty("startUtc", out var start) && start.ValueKind == JsonValueKind.String)
                    _utc.Text = start.GetString() ?? "";
            }
            _info = info;
            _recordingSummary.Text = $"{Path.GetFileName(_source.Text)} · {info.SampleRate:N0} S/s · {TimeSpan.FromSeconds(info.SampleCount / (double)info.SampleRate):hh\\:mm\\:ss}";
            _status.Text = "Recording ready";
        }
        finally { _inspecting = false; }
        if (infer) await InferProfileAsync(info, token);
        RefreshCommands();
        _tabs.SelectedIndex = 0;
        await ScanAsync(token, preview: true);
    }

    private Task UploadAsync(string id, CancellationToken token) => UploadPathAsync(_file, id, token);

    private async Task UploadPathAsync(string path, string id, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        byte[] buffer = new byte[1024 * 1024];
        long offset = 0;
        while (offset < stream.Length)
        {
            stream.Position = offset;
            int size = (int)Math.Min(buffer.Length, stream.Length - offset);
            await stream.ReadExactlyAsync(buffer.AsMemory(0, size), token);
            var result = await _client.UploadReplayAsync(new ReplayUpload
            {
                RecordingId = id, Offset = offset, TotalBytes = stream.Length, Data = ByteString.CopyFrom(buffer, 0, size)
            }, token);
            if (result.ReceivedBytes <= offset || result.ReceivedBytes > stream.Length)
                throw new IOException("Invalid upload receipt.");
            offset = result.ReceivedBytes;
            _status.Text = $"{offset:N0} / {stream.Length:N0} bytes";
        }
    }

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

    private (long First, long End) Range()
    {
        var info = _info ?? throw new InvalidOperationException("Inspect recording first.");
        return ((long)Math.Round(_first.Value * info.SampleRate),
            Math.Min(info.SampleCount, (long)Math.Round(_end.Value * info.SampleRate)));
    }

    private async Task ScanAsync(CancellationToken token, bool preview = false)
    {
        var range = Range();
        if (preview && _info is { } info) range.End = Math.Min(range.End, range.First + 2_000_000L);
        if (range.End <= range.First) throw new ArgumentException("Select a nonempty recording interval.");
        _status.Text = "Scanning recording spectrum...";
        var spectrum = await _client.ReplaySpectrumAsync(new ReplayViewport
        {
            Input = Input(), FirstSample = range.First, EndSample = range.End, FftSize = 1024, Rows = 128
        }, token);
        if (spectrum.Rows.Count == 0) return;
        _displaySpectrum = spectrum;
        _frequencyScale.Text = $"{-spectrum.SampleRate / 2:N0} Hz     ·     0 Hz     ·     +{spectrum.SampleRate / 2:N0} Hz";
        _plotRange.Text = $"Spectrum: {range.First / (double)spectrum.SampleRate:F1}–{range.End / (double)spectrum.SampleRate:F1} s";
        if (!preview) _followPlayback.Checked = false;
        RefreshVisibleSpectrum();
        _status.Text = preview && range.End < Range().End ? "Preview ready — scan selected range for full waterfall" : "Spectrum ready — click a signal to tune";
    }

    private void RenderWaterfall(ReplaySpectrumReply spectrum)
    {
        var (first, count) = ViewBins(spectrum);
        _waterfall.UpdateRows(spectrum, _followPlayback.Checked && ReferenceEquals(spectrum, _playbackSpectrum), first, count);
        InvalidatePlots();
    }

}
