using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private readonly ReplayBufferedPlot _spectrumPlot = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(12, 20, 34) };
    private readonly TrackBar _seek = new() { Minimum = 0, Maximum = 1000, TickStyle = TickStyle.None, Dock = DockStyle.Fill, AutoSize = false, Height = 26 };
    private readonly Label _frequencyScale = new() { AutoSize = true };
    private readonly Label _frameCount = new() { AutoSize = true, Text = "0 frames" };
    private readonly Label _timeDisplay = new() { AutoSize = true, Text = "00:00 / 00:00" };
    private readonly Label _plotRange = new() { AutoSize = true };
    private readonly Button _open = new() { Text = "Open IQ recording", AutoSize = true };
    private readonly Button _station = new() { Text = "Station recordings", AutoSize = true };
    private ReplaySpectrumReply? _displaySpectrum;
    private bool _updatingSeek;

    private SplitContainer _inspectorSplit = null!;
    private double _signalFraction = .64;
    private int _inspectorLogicalWidth = 360;
    private bool _layoutInitialized;
    private string LayoutPreference => Path.Combine(VE3NEA.Utils.GetUserDataFolder(), _localFiles ? "OfflineReplayLayout.local.json" : "OfflineReplayLayout.remote.json");

    private void LoadWorkbenchLayout()
    {
        try
        {
            if (!File.Exists(LayoutPreference)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(LayoutPreference));
            var root = doc.RootElement;
            if (root.TryGetProperty("signalFraction", out var fraction) && fraction.TryGetDouble(out double value) && double.IsFinite(value))
                _signalFraction = Math.Clamp(value, .35, .85);
            if (root.TryGetProperty("inspectorWidth", out var width) && width.TryGetInt32(out int pixels))
                _inspectorLogicalWidth = Math.Clamp(pixels, 300, 520);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { Serilog.Log.Warning(error, "Could not load replay workbench layout"); }
    }

    private void SaveWorkbenchLayout()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LayoutPreference)!);
            File.WriteAllText(LayoutPreference, JsonSerializer.Serialize(new { signalFraction = _signalFraction, inspectorWidth = _inspectorLogicalWidth }));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Serilog.Log.Warning(error, "Could not save replay workbench layout"); }
    }

    private readonly Button _primaryPlayback = new() { Text = "Start decoding", AutoSize = true, MinimumSize = new Size(120, 32) };
    private readonly TabControl _inspectorTabs = new() { Name = "ReplayInspectorTabs", Dock = DockStyle.Fill };
    private readonly Button _details = new() { Text = "Frame details", AutoSize = true };
    private readonly ReplayBufferedPlot _eventTrack = new() { Name = "ReplayEventTrack", Dock = DockStyle.Fill, Height = 18, BackColor = Color.FromArgb(20, 29, 41) };

    private void BuildWorkbench()
    {
        LoadWorkbenchLayout();
        SuspendLayout();
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(8) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        root.Controls.Add(BuildSessionHeader(), 0, 0);

        _inspectorSplit = new SplitContainer { Name = "ReplayInspectorSplit", Dock = DockStyle.Fill, Size = new Size(1200, 640),
            SplitterWidth = 6, FixedPanel = FixedPanel.Panel2, SplitterDistance = 834, Panel2Collapsed = true };
        var main = new SplitContainer { Name = "ReplayMainSplit", Dock = DockStyle.Fill, Orientation = Orientation.Horizontal,
            Size = new Size(1000, 640), SplitterWidth = 6, SplitterDistance = 400 };
        var signal = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        signal.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        signal.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        signal.Controls.Add(BuildSignal(), 0, 0);

        signal.Controls.Add(BuildTransport(), 0, 1);
        main.Panel1.Controls.Add(signal);

        _tabs.Name = "ReplayResultTabs";
        _tabs.TabPages.Add(BuildResults());
        var trends = new TabPage("Data trends");
        _qualityPlot.Dock = DockStyle.Fill;
        _qualityPlot.Paint += (_, args) => PaintQuality(args.Graphics);
        _trendField.Items.Add("SNR / CFO");
        _trendField.SelectedIndex = 0;
        _trendField.SelectedIndexChanged += (_, _) => _qualityPlot.Invalidate();
        var trendLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        trendLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        trendLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        trendLayout.Controls.Add(Row(LabelFor("Field"), _trendField), 0, 0);
        trendLayout.Controls.Add(_qualityPlot, 0, 1);
        trends.Controls.Add(trendLayout);
        _tabs.TabPages.Add(trends);
        _tabs.TabPages.Add(BuildAdvanced());
        _tabs.TabPages.Add(BuildTools());
        var media = new TabPage("Media products");
        var mediaFlow = ScrollPage(media);
        mediaFlow.Controls.Add(Row(_products, ButtonFor("Save artifact", SaveArtifactAsync)));
        mediaFlow.Controls.Add(Row(ButtonFor("Export attempt details", () => SaveAsync("attempt.json")), ButtonFor("Export raw frames", () => SaveAsync("raw-frames.jsonl"))));
        _tabs.TabPages.Add(media);
        var overview = new TabPage("Telemetry overview");
        _overviewFields.Columns.Add("Field", 240);
        _overviewFields.Columns.Add("Value", 300);
        overview.Controls.Add(_overviewFields);
        _tabs.TabPages.Add(overview);
        main.Panel2.Controls.Add(_tabs);
        main.SizeChanged += (_, _) =>
        {
            if (_layoutInitialized || main.Height < 360) return;
            int available = main.Height - main.SplitterWidth;
            main.SplitterDistance = Math.Clamp((int)(available * _signalFraction), main.Panel1MinSize, available - main.Panel2MinSize);
            _layoutInitialized = true;
        };
        main.SplitterMoved += (_, _) =>
        {
            if (!_layoutInitialized || main.Height <= main.SplitterWidth) return;
            _signalFraction = Math.Clamp(main.SplitterDistance / (double)(main.Height - main.SplitterWidth), .35, .85);
            SaveWorkbenchLayout();
        };
        _inspectorSplit.SplitterMoved += (_, _) =>
        {
            if (!_layoutInitialized || _inspectorSplit.Panel2Collapsed) return;
            int width = (int)Math.Round(_inspectorSplit.Panel2.Width * 96.0 / DeviceDpi);
            if (width < 300 || width > 520) return;
            _inspectorLogicalWidth = width;
            SaveWorkbenchLayout();
        };
        _inspectorSplit.Panel1.Controls.Add(main);
        _inspectorSplit.Panel2.Controls.Add(BuildInspector());
        root.Controls.Add(_inspectorSplit, 0, 1);
        root.Controls.Add(_status, 0, 2);
        Controls.Add(root);
        ResumeLayout(true);
    }

    private Control BuildSessionHeader()
    {
        _open.Click += async (_, _) => await RunUiAsync(ChooseFileAsync);
        _station.Click += async (_, _) => await RunUiAsync(ListFilesAsync);
        var header = new TableLayoutPanel { Name = "ReplaySessionHeader", Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
        var source = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 3 };
        source.Controls.Add(Row(_open, ButtonFor("Import metadata", ChooseMetadataAsync)), 0, 0);
        _recordingSummary.AutoSize = false;
        _recordingSummary.AutoEllipsis = true;
        _recordingSummary.Dock = DockStyle.Fill;
        _recordingSummary.Height = 27;
        source.Controls.Add(_recordingSummary, 0, 1);
        if (!_localFiles) { _stationFiles.Width = 190; source.Controls.Add(Row(_station, _stationFiles), 0, 2); }
        else source.Controls.Add(Row(_presetCount), 0, 2);
        var selection = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 3 };
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _preset.Dock = _catalog.Dock = DockStyle.Fill;
        selection.Controls.Add(LabelFor("Satellite"), 0, 0);
        selection.Controls.Add(_preset, 1, 0);
        selection.Controls.Add(LabelFor("Telemetry transmitter"), 0, 1);
        selection.Controls.Add(_catalog, 1, 1);
        var search = Row(_query, ButtonFor("SEARCH", SearchAsync), ButtonFor("Browse all telemetry", BrowseCatalogAsync));
        selection.Controls.Add(search, 0, 2);
        selection.SetColumnSpan(search, 2);
        header.Controls.Add(source, 0, 0);
        header.Controls.Add(selection, 1, 0);
        return header;
    }

    private Control BuildTransport()
    {
        var transport = new TableLayoutPanel { Name = "ReplayTransport", Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 3 };
        _primaryPlayback.BackColor = Color.FromArgb(22, 104, 164);
        _primaryPlayback.ForeColor = Color.White;
        _primaryPlayback.FlatStyle = FlatStyle.Flat;
        _primaryPlayback.Click += async (_, _) =>
        {
            if (_pause.Enabled) await ControlSafelyAsync("pause");
            else if (_resume.Enabled) await ControlSafelyAsync("resume");
            else if (_start.Enabled) await RunOperationAsync(StartAsync);
        };
        transport.Controls.Add(Row(_primaryPlayback, _stop, _cancel, LabelFor("Next run speed"), _speed, _timeDisplay), 0, 0);
        transport.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        transport.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        transport.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        transport.Controls.Add(_eventTrack, 0, 1);
        transport.Controls.Add(_seek, 0, 2);
        _eventTrack.Paint += (_, args) => PaintEventTrack(args.Graphics);
        _eventTrack.MouseDown += (_, args) => SelectEventAt(args.X);
        _seek.Scroll += (_, _) => SeekSelection();
        _first.ValueChanged += (_, _) => RefreshSeek();
        _end.ValueChanged += (_, _) => RefreshSeek();
        return transport;
    }

    private Control BuildSignal()
    {
        var layout = new TableLayoutPanel { Name = "ReplaySignalMonitor", Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(4) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _profileSummary.AutoSize = false;
        _profileSummary.AutoEllipsis = true;
        _profileSummary.Height = 26;
        _profileSummary.Dock = DockStyle.Fill;
        layout.Controls.Add(_profileSummary, 0, 0);
        _zoom.Width = 65;
        _zoom.SelectedIndexChanged += (_, _) => RefreshVisibleSpectrum();
        var plots = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        _spectrumPlot.Margin = _waterfall.Margin = Padding.Empty;
        plots.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        plots.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        plots.Controls.Add(_spectrumPlot, 0, 0);
        plots.Controls.Add(_waterfall, 0, 1);
        layout.Controls.Add(plots, 0, 1);
        _frequencyScale.AutoSize = false;
        _frequencyScale.Dock = DockStyle.Fill;
        _frequencyScale.TextAlign = ContentAlignment.MiddleCenter;
        layout.Controls.Add(_frequencyScale, 0, 2);
        layout.Controls.Add(Row(_autoTune, LabelFor("Offset Hz"), _offset,
            LabelFor("Zoom"), _zoom, ButtonFor("Reset view", () => { ResetSpectrumView(); return Task.CompletedTask; }),
            ButtonFor("Scan selected range", () => RunOperationAsync(ScanReadyAsync))), 0, 3);
        _spectrumPlot.Paint += (_, e) => PaintSpectrum(e.Graphics);
        BindSpectrumNavigation(_spectrumPlot);
        BindSpectrumNavigation(_waterfall);
        _waterfall.Paint += (_, e) => PaintTuning(e.Graphics, _waterfall.ClientSize, includeProgress: !_followPlayback.Checked || _playbackSpectrum is null);
        _offset.ValueChanged += (_, _) => InvalidatePlots();
        _bandwidth.ValueChanged += (_, _) => InvalidatePlots();
        _conjugate.CheckedChanged += (_, _) => InvalidatePlots();
        return layout;
    }

    private TabPage BuildResults()
    {
        var page = new TabPage("Replay results");
        _frames.Columns.Add("Time (s)", 95);
        _frames.Columns.Add("Framing", 125);
        _frames.Columns.Add("CRC", 100);
        _frames.Columns.Add("SNR (dB)", 90);
        _frames.Columns.Add("CFO (Hz)", 90);
        _frames.Columns.Add("Bytes", 70);
        _frames.Name = "ReplayFrameList";
        _frames.VirtualMode = true;
        _frames.RetrieveVirtualItem += (_, args) => args.Item = new ListViewItem(_frameRows[args.ItemIndex].Columns);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _history.Width = 165;
        _details.Click += (_, _) => ShowInspector(_inspectorSplit.Panel2Collapsed);
        layout.Controls.Add(Row(ButtonFor("History", ListJobsAsync), _history, _frameCount, _details,
            ButtonFor("Export frames", () => SaveAsync("frames.jsonl")), _showFailedEvents), 0, 0);
        _showFailedEvents.CheckedChanged += (_, _) => _eventTrack.Invalidate();
        layout.Controls.Add(_frames, 0, 1);
        page.Controls.Add(layout);
        return page;
    }

    private Control BuildInspector()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(5) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(Row(LabelFor("Frame details"), ButtonFor("Close", () => { ShowInspector(false); return Task.CompletedTask; }),
            ButtonFor("Locate frame", () => { LocateSelectedFrame(); return Task.CompletedTask; }), _pinFrame), 0, 0);
        _pinFrame.CheckedChanged += (_, _) => { if (!_pinFrame.Checked) ShowSelectedFrame(); };
        var tabs = _inspectorTabs;
        var parsed = new TabPage("Parsed fields");
        _fieldGrid.Columns.Add("Field", 150);
        _fieldGrid.Columns.Add("Value", 170);
        parsed.Controls.Add(_fieldGrid);
        var raw = new TabPage("Raw frame");
        raw.Controls.Add(_frameDetails);
        var rawActions = Row(ButtonFor("Copy HEX", CopyInspectedHexAsync), ButtonFor("Save frame BIN", SaveInspectedBinAsync));
        rawActions.Dock = DockStyle.Top;
        raw.Controls.Add(rawActions);
        tabs.TabPages.Add(parsed);
        tabs.TabPages.Add(raw);
        var signal = new TabPage("Signal quality");
        signal.Controls.Add(_frameSignalDetails);
        tabs.TabPages.Add(signal);
        layout.Controls.Add(tabs, 0, 1);
        return layout;
    }

    private void ShowInspector(bool visible)
    {
        if (!visible) { _inspectorSplit.Panel2Collapsed = true; return; }
        if (!_inspectorSplit.Panel2Collapsed) return;
        _inspectorSplit.Panel2Collapsed = false;
        int width = _inspectorSplit.ClientSize.Width - _inspectorSplit.SplitterWidth;
        if (width >= _inspectorSplit.Panel1MinSize + _inspectorSplit.Panel2MinSize)
        {
            int preferred = Math.Min(width / 2, (int)Math.Round(_inspectorLogicalWidth * DeviceDpi / 96.0));
            _inspectorSplit.SplitterDistance = Math.Clamp(width - preferred, _inspectorSplit.Panel1MinSize, width - _inspectorSplit.Panel2MinSize);
        }
    }

    private void PaintEventTrack(Graphics graphics)
    {
        if (_info is not { SampleRate: > 0 } info || info.SampleCount <= 0 || _eventTrack.Width <= 1) return;
        double duration = info.SampleCount / (double)info.SampleRate;
        using var verified = new Pen(Color.FromArgb(85, 197, 150), 2);
        using var failed = new Pen(Color.FromArgb(220, 163, 77), 2);
        foreach (var row in _frameRows)
        {
            if (row.Time is not double time || (row.Verified != true && !_showFailedEvents.Checked)) continue;
            float x = (float)(Math.Clamp(time / duration, 0, 1) * (_eventTrack.Width - 1));
            graphics.DrawLine(row.Verified == true ? verified : failed, x, 3, x, _eventTrack.Height - 3);
        }
    }

    private void SelectEventAt(int x)
    {
        if (_info is not { SampleRate: > 0 } info || info.SampleCount <= 0 || _eventTrack.Width <= 1) return;
        double duration = info.SampleCount / (double)info.SampleRate;
        double closest = 8;
        int selected = -1;
        for (int i = 0; i < _frameRows.Count; i++)
        {
            var row = _frameRows[i];
            if (row.Time is not double time || (row.Verified != true && !_showFailedEvents.Checked)) continue;
            double distance = Math.Abs(x - time / duration * (_eventTrack.Width - 1));
            if (distance < closest) { closest = distance; selected = i; }
        }
        if (selected < 0) return;
        _tabs.SelectedIndex = 0;
        _frames.SelectedIndices.Clear();
        _frames.SelectedIndices.Add(selected);
        _frames.EnsureVisible(selected);
        ShowInspector(true);
    }

    private void LocateSelectedFrame()
    {
        if (!_seek.Enabled || _inspectedFrame is not string raw) return;
        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("recordingSeconds", out var t) || !t.TryGetDouble(out double seconds) || !double.IsFinite(seconds)) return;
        _first.Value = Math.Clamp((decimal)seconds, _first.Minimum, Math.Max(_first.Minimum, Math.Min(_first.Maximum, _end.Value - .001m)));
    }

    private TabPage BuildAdvanced()
    {
        var page = new TabPage("Advanced settings");
        var flow = ScrollPage(page);
        flow.Controls.Add(Row(LabelFor("Format"), _format, LabelFor("Sample rate"), _rate, _bigEndian, _swap,
            ButtonFor("Import / inspect", () => RunOperationAsync(InspectAsync))));
        flow.Controls.Add(Row(LabelFor("UTC"), _utc, _conjugate));
        flow.Controls.Add(Row(_followPlayback, _plotRange, _resultSummary));
        flow.Controls.Add(Row(LabelFor("Start (s)"), _first, LabelFor("End (s)"), _end,
            ButtonFor("Whole recording", WholeRecordingAsync), _progress));
        flow.Controls.Add(Row(LabelFor("Bandwidth Hz (0 auto)"), _bandwidth,
            LabelFor("Spectral AFC search ±Hz (0 off)"), _afcSearch, LabelFor("AFC peak/noise threshold dB"), _afcConfidence));
        flow.Controls.Add(Row(ButtonFor("Edit decoder", EditProfileAsync), ButtonFor("Import decoder profile", ImportProfileAsync), ButtonFor("Export decoder profile", ExportProfileAsync)));
        flow.Controls.Add(Row(ButtonFor("Frequency trajectory", EditTrajectoryAsync), ButtonFor("Historical Doppler", EditHistoricalAsync), _correctionSummary));
        return page;
    }

    private TabPage BuildTools()
    {
        var page = new TabPage("Analysis tools");
        var flow = ScrollPage(page);
        flow.Controls.Add(Row(LabelFor("Offset sweep (Hz)"), _batchOffsets,
            ButtonFor("Start grouped attempts", () => RunOperationAsync(StartBatchAsync)),
            ButtonFor("Compare attempts", () => RunOperationAsync(CompareAsync)),
            ButtonFor("Export merged verified frames", () => RunOperationAsync(ExportMergedFramesAsync))));
        flow.Controls.Add(Row(ButtonFor("Reparse archived frames", ReparseSelectedAttemptAsync)));
        BuildRecoveryControls(flow);
        BuildSegmentControls(flow);
        return page;
    }

    private static FlowLayoutPanel ScrollPage(TabPage page)
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true,
            FlowDirection = FlowDirection.TopDown, WrapContents = false };
        page.Controls.Add(flow);
        return flow;
    }

    private bool HasSource => _file.Length > 0 || _stationFiles.SelectedIndex >= 0;

    private void InvalidateInspection()
    {
        if (_inspecting) return;
        _info = null;
        _recordingSummary.Text = HasSource ? "Recording needs inspection" : "Open a recording to begin";
        _waterfall.Clear();
        _displaySpectrum = null;
        _playbackSpectrum = null;
        ResetSpectrumQueue();
        _spectrumCursor = 0;
        _spectrumDrained = false;
        _plotRange.Text = "";
        _frequencyScale.Text = "";
        InvalidatePlots();
        RefreshCommands();
    }

    private void ResetRecording(string path)
    {
        _source.Text = path;
        _metadataJson = "";
        _utc.Clear();
        _frequencyKnots.Clear();
        _historicalConfig = null;
        RefreshCorrectionSummary();
        _followPlayback.Checked = true;
        _resettingTune = true;
        _offset.Value = 0;
        _autoTune.Checked = true;
        _resettingTune = false;
        _bandwidth.Value = 0;
        _afcSearch.Value = 0;
        _swap.Checked = _bigEndian.Checked = _conjugate.Checked = false;
        SetProfile(new TelemetryRxConfiguration { Input = "iq-cf32", DecodeMedia = true }, clearCatalog: true);
        InvalidateInspection();
        ResetSpectrumView();
        _tabs.SelectedIndex = 0;
    }

    private void RefreshCommands()
    {
        bool busy = _operation is not null;
        _start.Enabled = (HasSource || _segmentsList.Items.Count > 0) && !busy && CurrentProfile().NoradId > 0 && !TransportTargets.Any(ActiveReplay);
        _autoTune.Enabled = _historicalConfig is null && _frequencyKnots.Count == 0;
        var jobs = TransportTargets;
        _pause.Enabled = jobs.Any(j => j.State == "Running");
        _resume.Enabled = jobs.Any(j => j.State == "Paused");
        _primaryPlayback.Enabled = _pause.Enabled || _resume.Enabled || _start.Enabled;
        _primaryPlayback.Text = _pause.Enabled ? "Pause" : _resume.Enabled ? "Resume" : "Start decoding";
        _stop.Enabled = jobs.Any(j => j.State is "Ready" or "Running" or "Paused");
        _cancel.Enabled = busy;
        _open.Enabled = _station.Enabled = _stationFiles.Enabled = !busy;
        _format.Enabled = _rate.Enabled = _swap.Enabled = _bigEndian.Enabled = !busy;
        _preset.Enabled = _catalog.Enabled = !busy;
        _seek.Enabled = _info is not null && !busy && _segmentsList.Items.Count == 0 && !jobs.Any(ActiveReplay);
        _first.Enabled = _end.Enabled = _segmentsList.Items.Count == 0 && !busy && !jobs.Any(ActiveReplay);
        RefreshSeek();
    }

    private async Task RunUiAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (error is RpcException or IOException or UnauthorizedAccessException or
            ArgumentException or FormatException or JsonException or InvalidOperationException or OperationCanceledException)
        { if (!_disposed) _status.Text = error.Message; }
    }

    private async Task BrowseCatalogAsync()
    {
        _query.Clear();
        await RefreshPresetCatalogAsync(force: true);
        ApplySatelliteFilter("");
    }

    private Task ControlSafelyAsync(string operation) => RunUiAsync(() => ControlAsync(operation));

    private async Task ScanReadyAsync(CancellationToken token)
    {
        if (_info is null) await InspectAsync(token);
        await ScanAsync(token);
    }

    private Task WholeRecordingAsync()
    {
        if (_info is not null) { _first.Value = 0; _end.Value = Math.Min(_end.Maximum, (decimal)_info.SampleCount / _info.SampleRate); }
        return Task.CompletedTask;
    }

    private void SeekSelection()
    {
        if (_updatingSeek || _info is null) return;
        decimal seconds = (decimal)_info.SampleCount / _info.SampleRate;
        _first.Value = Math.Min(_first.Maximum, Math.Max(0, Math.Min(seconds - 1m / _info.SampleRate, seconds * _seek.Value / 1000)));
        if (_first.Value >= _end.Value) _end.Value = Math.Min(_end.Maximum, seconds);
    }

    private void RefreshSeek()
    {
        _eventTrack.Invalidate();
        if (_info is null) { _seek.Value = 0; return; }
        double duration = _info.SampleCount / (double)_info.SampleRate;
        _updatingSeek = true;
        try
        {
            double position = _currentJob is { } job && job.RecordingId == _info.Input.RecordingId && job.SampleRate > 0
                && ActiveReplay(job) ? job.SamplesConsumed / (double)job.SampleRate : (double)_first.Value;
            _seek.Value = (int)Math.Clamp(1000 * position / Math.Max(.001, duration), 0, 1000);
        }
        finally { _updatingSeek = false; }
        if (_currentJob is null || _currentJob.RecordingId != _info.Input.RecordingId)
            _timeDisplay.Text = $"{_first.Value:F1} / {duration:F1} s";
    }
}
