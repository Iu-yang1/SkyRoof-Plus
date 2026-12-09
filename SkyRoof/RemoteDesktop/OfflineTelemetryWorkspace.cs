using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

/// <summary>Independent receive-only recording workspace. The station client is
/// shared, but its live radio/modem methods are never called by this control.</summary>
internal sealed class OfflineTelemetryWorkspace : UserControl
{
    private readonly IOfflineReplayClient _client;
    private readonly bool _localFiles;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private CancellationTokenSource? _operation;
    private readonly Label _status = new() { AutoSize = true };
    private readonly TextBox _source = new() { Width = 380, ReadOnly = true };
    private readonly ComboBox _format = Choice("wave", "real-if", "sigmf", "cf32", "cs16", "cu8");
    private readonly NumericUpDown _rate = Number(1, int.MaxValue, 48000);
    private readonly CheckBox _swap = new() { Text = "Swap IQ", AutoSize = true };
    private readonly CheckBox _bigEndian = new() { Text = "Big endian", AutoSize = true };
    private readonly CheckBox _conjugate = new() { Text = "Conjugate IQ", AutoSize = true };
    private readonly ComboBox _stationFiles = new() { Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _query = new() { Width = 130 };
    private readonly ComboBox _catalog = new() { Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _preset = Choice("AO-73", "UNNE-1B", "ARICA-2");
    private readonly TextBox _profile = new() { Multiline = true, Width = 700, Height = 100, ScrollBars = ScrollBars.Both };
    private readonly NumericUpDown _first = Number(0, 1_000_000_000, 0, 3);
    private readonly NumericUpDown _end = Number(0, 1_000_000_000, 0, 3);
    private readonly NumericUpDown _offset = Number(-1_000_000_000, 1_000_000_000, 0, 1);
    private readonly NumericUpDown _bandwidth = Number(0, 48000, 0, 1);
    private readonly ComboBox _speed = Choice("MAX", "1", "2", "4", "8");
    private readonly TextBox _utc = new() { Width = 220 };
    private readonly TextBox _batchOffsets = new() { Width = 160, PlaceholderText = "-800,0,800" };
    private readonly TextBox _historical = new() { Width = 700, Height = 64, Multiline = true, PlaceholderText = "{\"tleLine1\":\"\",\"tleLine2\":\"\",\"carrierHz\":145935000,\"centerHz\":145935000,\"latitudeDegrees\":0,\"longitudeDegrees\":0}" };
    private readonly TextBox _track = new() { Width = 700, Height = 48, Multiline = true };
    private readonly PictureBox _waterfall = new() { Width = 700, Height = 180, SizeMode = PictureBoxSizeMode.StretchImage };
    private readonly ComboBox _history = new() { Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ListBox _frames = new() { Dock = DockStyle.Fill, HorizontalScrollbar = true };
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
        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildSetup());
        tabs.TabPages.Add(BuildResults());
        Controls.Add(tabs);
        Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 30, Controls = { _status } });
        _profile.Text = JsonFormatter.Default.Format(Preset("AO-73"));
        _preset.SelectionChangeCommitted += (_, _) => _profile.Text = JsonFormatter.Default.Format(Preset(_preset.Text));
        _catalog.SelectionChangeCommitted += (_, _) => LoadCatalogProfile();
        _stationFiles.SelectionChangeCommitted += (_, _) => SelectStationRecording();
        _format.SelectedIndexChanged += (_, _) => _info = null;
        _rate.ValueChanged += (_, _) => _info = null;
        _swap.CheckedChanged += (_, _) => _info = null;
        _bigEndian.CheckedChanged += (_, _) => _info = null;
        _history.SelectionChangeCommitted += (_, _) => { if (_history.SelectedItem is JobChoice item) SelectAttempt(item.Job.AttemptId); };
        _frames.SelectedIndexChanged += (_, _) => _frameDetails.Text = _frames.SelectedItem?.ToString() ?? "";
        _waterfall.MouseDown += (_, e) => TuneWaterfall(e.X);
        _timer.Tick += async (_, _) => await PollAsync();
        VisibleChanged += (_, _) => _timer.Enabled = IsHandleCreated && Visible && !_disposed;
        HandleCreated += (_, _) => _timer.Enabled = Visible && !_disposed;
        HandleDestroyed += (_, _) => _timer.Stop();
        RemoteUi.BindTree(this);
    }

    private TabPage BuildSetup()
    {
        var page = new TabPage("Recording and decode");
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        flow.Controls.Add(Row(ButtonFor("Open IQ recording", ChooseFileAsync), _source, ButtonFor("Import metadata", ChooseMetadataAsync)));
        if (!_localFiles) flow.Controls.Add(Row(ButtonFor("Station recordings", ListFilesAsync), _stationFiles));
        flow.Controls.Add(Row(LabelFor("Format"), _format, LabelFor("Sample rate"), _rate, _bigEndian, _swap,
            ButtonFor("Import / inspect", () => RunOperationAsync(InspectAsync))));
        flow.Controls.Add(Row(LabelFor("Satellite / NORAD"), _query, ButtonFor("SEARCH", SearchAsync), _catalog));
        flow.Controls.Add(Row(LabelFor("PRESET"), _preset, LabelFor("Protocol profile / JSON overrides")));
        flow.Controls.Add(_profile);
        flow.Controls.Add(Row(LabelFor("Start (s)"), _first, LabelFor("End (s)"), _end, LabelFor("Offset Hz"), _offset));
        flow.Controls.Add(Row(LabelFor("Bandwidth Hz (0 auto)"), _bandwidth, _conjugate, LabelFor("UTC"), _utc));
        flow.Controls.Add(Row(LabelFor("Frequency track JSON"), _track));
        flow.Controls.Add(Row(LabelFor("Historical orbit Doppler JSON"), _historical));
        flow.Controls.Add(Row(ButtonFor("Scan selected range", () => RunOperationAsync(ScanAsync)),
            ButtonFor("Cancel operation", () => { _operation?.Cancel(); return Task.CompletedTask; })));
        flow.Controls.Add(_waterfall);
        flow.Controls.Add(Row(LabelFor("Speed"), _speed, ButtonFor("New decode attempt", () => RunOperationAsync(StartAsync)),
            ButtonFor("Pause", () => ControlAsync("pause")), ButtonFor("Resume", () => ControlAsync("resume")),
            ButtonFor("Stop", () => ControlAsync("stop")), _progress));
        flow.Controls.Add(Row(LabelFor("Offset sweep (Hz)"), _batchOffsets,
            ButtonFor("Start grouped attempts", () => RunOperationAsync(StartBatchAsync)),
            ButtonFor("Compare attempts", () => RunOperationAsync(CompareAsync))));
        page.Controls.Add(flow);
        return page;
    }

    private TabPage BuildResults()
    {
        var page = new TabPage("Replay results");
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Size = new Size(800, 400), SplitterDistance = 150 };
        split.Panel1.Controls.Add(_frames);
        split.Panel2.Controls.Add(_frameDetails);
        page.Controls.Add(split);
        page.Controls.Add(Row(ButtonFor("History", ListJobsAsync), _history));
        var artifacts = Row(_products, ButtonFor("Save artifact", SaveArtifactAsync),
            ButtonFor("Export frames", () => SaveAsync("frames.jsonl")));
        artifacts.Dock = DockStyle.Bottom;
        page.Controls.Add(artifacts);
        return page;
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
        try { await action(operation.Token); }
        finally { _operation = null; }
    }

    private Task ChooseFileAsync()
    {
        using var dialog = new OpenFileDialog { Filter = "IQ recordings|*.wav;*.rf64;*.sigmf-data;*.iq;*.cf32;*.cs16;*.cu8;*.raw;*.bin|All files|*.*" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            if (_file != dialog.FileName) _recordingId = Guid.NewGuid().ToString("N");
            _file = dialog.FileName;
            _stationFiles.SelectedIndex = -1;
            _source.Text = _file;
            string extension = Path.GetExtension(_file).ToLowerInvariant();
            _format.SelectedItem = _file.EndsWith(".if.wav", StringComparison.OrdinalIgnoreCase) ? "real-if" : extension == ".sigmf-data" ? "sigmf" : extension is ".wav" or ".rf64" ? "wave" : "cf32";
            string sidecar = extension == ".sigmf-data" ? Path.ChangeExtension(_file, ".sigmf-meta") : _file + ".json";
            _metadataJson = File.Exists(sidecar) ? File.ReadAllText(sidecar) : "";
            _info = null;
        }
        return Task.CompletedTask;
    }

    private Task ChooseMetadataAsync()
    {
        using var dialog = new OpenFileDialog { Filter = "Recording metadata|*.json;*.sigmf-meta|All files|*.*" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _metadataJson = File.ReadAllText(dialog.FileName);
            _info = null;
        }
        return Task.CompletedTask;
    }

    private async Task ListFilesAsync()
    {
        var page = await _client.ListStationRecordingsAsync("", _lifetime.Token);
        _stationFiles.Items.Clear();
        foreach (var file in page.Files.Where(f => f.Finalized)) _stationFiles.Items.Add(file.Name);
    }

    private void SelectStationRecording()
    {
        _file = ""; _recordingId = ""; _metadataJson = ""; _info = null;
        _source.Text = _stationFiles.Text;
        _format.SelectedItem = "wave";
    }

    private ReplayInput Input() => new()
    {
        RecordingId = _recordingId, StationRecording = _localFiles ? _file : _file.Length == 0 ? _stationFiles.Text : "",
        Format = _format.Text, SampleRate = (int)_rate.Value, SwapIq = _swap.Checked, BigEndian = _bigEndian.Checked, MetadataJson = _metadataJson
    };

    private async Task InspectAsync(CancellationToken token)
    {
        var input = Input();
        if (!_localFiles && _file.Length > 0) await UploadAsync(input.RecordingId, token);
        _info = await _client.InspectReplayAsync(input, token);
        _recordingId = _info.Input.RecordingId;
        _first.Value = 0;
        _end.Value = Math.Min(_end.Maximum, (decimal)_info.SampleCount / _info.SampleRate);
        using (var metadata = JsonDocument.Parse(_info.MetadataJson))
            if (metadata.RootElement.TryGetProperty("startUtc", out var start) && start.ValueKind == JsonValueKind.String)
                _utc.Text = start.GetString() ?? "";
        _status.Text = $"{_info.SampleCount:N0} IQ samples · {_info.SampleRate:N0} S/s";
    }

    private async Task UploadAsync(string id, CancellationToken token)
    {
        await using var stream = File.OpenRead(_file);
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
        var matches = await _client.SearchCatalogAsync(_query.Text, _lifetime.Token);
        _catalog.Items.Clear();
        foreach (var sat in matches.Satellites)
            foreach (var tx in sat.Transmitters.Where(t => t.Telemetry is not null))
                _catalog.Items.Add(new CatalogChoice(sat, tx));
        if (_catalog.Items.Count > 0) _catalog.SelectedIndex = 0;
        LoadCatalogProfile();
    }

    private void LoadCatalogProfile()
    {
        if (_catalog.SelectedItem is not CatalogChoice choice || choice.Transmitter.Telemetry is not { } p) return;
        var config = new TelemetryRxConfiguration
        {
            Enabled = true, NoradId = choice.Satellite.Norad, Satellite = choice.Satellite.Name,
            Transmitter = choice.Transmitter.Description, Input = "iq-cf32",
            Modulation = p.Modulation, Framing = p.Framing, Baud = p.Baud, DeviationHz = p.DeviationHz,
            DifferentialMode = p.DifferentialMode, Differential = p.DifferentialMode == "differential",
            Manchester = p.Manchester, DownlinkHz = choice.Transmitter.Link?.DownlinkLowHz ?? 0,
            AfCarrierHz = p.AfCarrierHz, Convolutional = p.Convolutional, FrameSize = p.FrameSize,
            RsInterleaving = p.RsInterleaving, RsBasis = p.RsBasis, RsMode = p.RsMode,
            ScramblerMode = p.ScramblerMode, DecoderProtocol = p.DecoderProtocol, DecodeMedia = true
        };
        _profile.Text = JsonFormatter.Default.Format(config);
    }

    private static TelemetryRxConfiguration Preset(string name) => name switch
    {
        "UNNE-1B" => new() { Enabled = true, Satellite = name, NoradId = 101101, Input = "iq-cf32",
            Modulation = "FSK", Framing = "HADES", Baud = 200, DeviationHz = 820, DecoderProtocol = "unne1b", DecodeMedia = true },
        "ARICA-2" => new() { Enabled = true, Satellite = name, NoradId = 68796, Input = "iq-cf32",
            Modulation = "GFSK", Framing = "AX25G3RUH", Baud = 4800, DeviationHz = 1200, DecodeMedia = true },
        _ => new() { Enabled = true, Satellite = "AO-73", NoradId = 39444, Input = "iq-cf32",
            Modulation = "BPSK", Framing = "AO40FEC", Baud = 1200, Differential = true, DifferentialMode = "differential" }
    };

    private (long First, long End) Range()
    {
        var info = _info ?? throw new InvalidOperationException("Inspect recording first.");
        return ((long)Math.Round(_first.Value * info.SampleRate),
            Math.Min(info.SampleCount, (long)Math.Round(_end.Value * info.SampleRate)));
    }

    private async Task ScanAsync(CancellationToken token)
    {
        var range = Range();
        var spectrum = await _client.ReplaySpectrumAsync(new ReplayViewport
        {
            Input = Input(), FirstSample = range.First, EndSample = range.End, FftSize = 1024, Rows = 128
        }, token);
        if (spectrum.Rows.Count == 0) return;
        var image = new Bitmap(spectrum.FftSize, spectrum.Rows.Count);
        int y = 0;
        foreach (var row in spectrum.Rows)
        {
            int x = 0;
            foreach (float db in row.Dbfs)
            {
                double v = Math.Clamp((db + 110) / 100, 0, 1);
                image.SetPixel(x++, y, Color.FromArgb((int)(255 * Math.Max(0, (v - .55) / .45)),
                    (int)(255 * Math.Max(0, (v - .25) / .75)), (int)(255 * Math.Min(1, v * 2))));
            }
            y++;
        }
        var previous = _waterfall.Image;
        _waterfall.Image = image;
        previous?.Dispose();
    }

    private void TuneWaterfall(int x)
    {
        if (_info is null || _waterfall.Image is null) return;
        decimal hz = (x / (decimal)_waterfall.Width - 0.5m) * _info.SampleRate;
        _offset.Value = Math.Clamp(hz, _offset.Minimum, _offset.Maximum);
    }

    private ReplayStart BuildRequest()
    {
        var range = Range();
        var profile = JsonParser.Default.Parse<TelemetryRxConfiguration>(_profile.Text);
        profile.Input = "iq-cf32"; profile.KissPort = 0; profile.UploadSatnogs = false;
        var request = new ReplayStart
        {
            Input = Input(), Profile = profile, FirstSample = range.First, EndSample = range.End,
            OffsetHz = (double)_offset.Value, Conjugate = _conjugate.Checked, RecordingStartUtc = _utc.Text.Trim(),
            Speed = _speed.Text == "MAX" ? 0 : double.Parse(_speed.Text, CultureInfo.InvariantCulture)
        };
        if (_bandwidth.Value > 0) request.BandwidthHz = (double)_bandwidth.Value;
        if (_track.Text.Trim().Length > 0)
        {
            var knots = JsonParser.Default.Parse<ReplayStart>("{\"frequencyTrack\":" + _track.Text + "}");
            request.FrequencyTrack.AddRange(knots.FrequencyTrack);
        }
        if (_historical.Text.Trim().Length > 0)
            request.HistoricalDoppler = JsonParser.Default.Parse<ReplayHistoricalDoppler>(_historical.Text);
        return request;
    }

    private async Task StartAsync(CancellationToken token)
    {
        var job = await _client.StartReplayAsync(BuildRequest(), token);
        SelectAttempt(job.AttemptId);
        ShowJob(job);
    }

    private async Task StartBatchAsync(CancellationToken token)
    {
        var request = new ReplayBatchRequest { SessionId = Guid.NewGuid().ToString("N") };
        var template = BuildRequest();
        foreach (string item in _batchOffsets.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var attempt = template.Clone();
            attempt.OffsetHz = double.Parse(item, CultureInfo.InvariantCulture);
            request.Attempts.Add(attempt);
        }
        var reply = await _client.StartReplayBatchAsync(request, token);
        var jobs = reply.Entries.Where(e => e.Job is not null).Select(e => e.Job).ToArray();
        _batchIds = jobs.Select(j => j.AttemptId).ToArray();
        foreach (var job in jobs) _history.Items.Add(new JobChoice(job));
        if (_batchIds.Length > 0) SelectAttempt(_batchIds[0]);
        _status.Text = string.Join("; ", reply.Entries.Where(e => e.Error.Length > 0).Select(e => e.Error));
    }

    private async Task CompareAsync(CancellationToken token)
    {
        var request = new ReplayCompareRequest();
        request.AttemptIds.AddRange(_batchIds.Length > 0 ? _batchIds : _attempt.Length > 0 ? new[] { _attempt } : []);
        var result = await _client.CompareReplayAsync(request, token);
        using var dialog = new Form { Text = RemoteUi.Text("Compare attempts"), Width = 900, Height = 450 };
        var text = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
            Text = JsonFormatter.Default.Format(result) };
        dialog.Controls.Add(text);
        dialog.ShowDialog(this);
    }

    private async Task ControlAsync(string operation)
    {
        if (_attempt.Length == 0) return;
        ShowJob(await _client.ControlReplayAsync(new ReplayControl { AttemptId = _attempt, Operation = operation }, _lifetime.Token));
    }

    private async Task ListJobsAsync()
    {
        var result = await _client.ListReplayJobsAsync(_lifetime.Token);
        _history.Items.Clear();
        foreach (var job in result.Jobs) _history.Items.Add(new JobChoice(job));
    }

    private void SelectAttempt(string id)
    {
        _attempt = id;
        _frameCursor = _productCursor = 0;
        _frames.Items.Clear(); _products.Items.Clear(); _frameDetails.Clear();
    }

    private async Task PollAsync()
    {
        if (_polling || _disposed || _attempt.Length == 0) return;
        _polling = true;
        string id = _attempt;
        try
        {
            var job = await _client.ReplayStatusAsync(id, _lifetime.Token);
            if (id != _attempt || _disposed) return;
            ShowJob(job);
            await PollResultsAsync(id);
        }
        catch (Exception error) when (error is RpcException or IOException or JsonException or OperationCanceledException)
        { if (!_disposed) _status.Text = error.Message; }
        finally { _polling = false; }
    }

    private async Task PollResultsAsync(string id)
    {
        var frames = await _client.ReplayResultsAsync(new ReplayPageRequest
        { AttemptId = id, Stream = "frames", Cursor = _frameCursor }, _lifetime.Token);
        var products = await _client.ReplayResultsAsync(new ReplayPageRequest
        { AttemptId = id, Stream = "products", Cursor = _productCursor }, _lifetime.Token);
        if (_disposed || id != _attempt) return;
        _frameCursor = frames.NextCursor; _productCursor = products.NextCursor;
        foreach (string line in frames.Lines)
        {
            _frames.Items.Add(line);
            if (_frames.Items.Count > 500) _frames.Items.RemoveAt(0);
        }
        foreach (string line in products.Lines) AddProduct(line);
    }

    private void AddProduct(string line)
    {
        using var doc = JsonDocument.Parse(line);
        foreach (string key in new[] { "file", "contiguous", "partial" })
            if (doc.RootElement.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String &&
                field.GetString() is { Length: > 0 } name && !_products.Items.Contains(name))
                _products.Items.Add(name);
    }

    private void ShowJob(ReplayJob job)
    {
        _status.Text = $"{job.Satellite} · {job.State} · {job.SamplesConsumed:N0}/{job.EndSample:N0} · {job.Detail}";
        _progress.Value = (int)(1000 * Math.Clamp((job.SamplesConsumed - job.FirstSample) /
            (double)Math.Max(1, job.EndSample - job.FirstSample), 0, 1));
    }

    private Task SaveArtifactAsync() => _products.SelectedItem is string name ? SaveAsync(name) : Task.CompletedTask;

    private async Task SaveAsync(string name)
    {
        if (_attempt.Length == 0) return;
        using var dialog = new SaveFileDialog { FileName = name, Filter = "All files|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await using var output = File.Create(dialog.FileName);
        await _client.CopyReplayArtifactAsync(new ReplayArtifactRequest { AttemptId = _attempt, Name = name }, output, _lifetime.Token);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _timer.Dispose();
            _operation?.Cancel();
            _lifetime.Cancel();
            _waterfall.Image?.Dispose();
            _lifetime.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed record CatalogChoice(CatalogSatellite Satellite, CatalogTransmitter Transmitter)
    {
        public override string ToString() => $"{Satellite.Name} · {Satellite.Norad} · {Transmitter.Description}";
    }
    private sealed record JobChoice(ReplayJob Job)
    {
        public override string ToString() => $"{Job.Satellite} · {Job.State} · {Job.AttemptId[..8]}";
    }
}
