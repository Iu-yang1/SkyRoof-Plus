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

    private void BuildWorkbench()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(8) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _open.Click += async (_, _) => await RunUiAsync(ChooseFileAsync);
        _station.Click += async (_, _) => await RunUiAsync(ListFilesAsync);
        var source = Row(_open);
        if (!_localFiles)
        {
            _stationFiles.Width = 220;
            source.Controls.AddRange([_station, _stationFiles]);
        }
        source.Controls.Add(_recordingSummary);
        root.Controls.Add(source, 0, 0);

        // Persistent transport, independent of which analysis/result tab is selected.
        var transport = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 2 };
        _start.BackColor = Color.FromArgb(22, 104, 164);
        _start.ForeColor = Color.White;
        _start.FlatStyle = FlatStyle.Flat;
        _progress.Width = 150;
        transport.Controls.Add(Row(_start, _pause, _resume, _stop, _cancel, LabelFor("Next run speed"), _speed, _timeDisplay), 0, 0);
        transport.Controls.Add(_seek, 0, 1);
        root.Controls.Add(transport, 0, 1);
        _seek.Scroll += (_, _) => SeekSelection();
        _first.ValueChanged += (_, _) => RefreshSeek();
        _end.ValueChanged += (_, _) => RefreshSeek();

        _tabs.TabPages.Add(BuildSignal());
        _tabs.TabPages.Add(BuildResults());
        _tabs.TabPages.Add(BuildAdvanced());
        _tabs.TabPages.Add(BuildTools());
        root.Controls.Add(_tabs, 0, 2);
        _status.Height = 26;
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);
    }

    private TabPage BuildSignal()
    {
        var page = new TabPage("Signal and decode");
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(4) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _catalog.Width = 380;
        var selection = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
        selection.Controls.Add(Row(LabelFor("Satellite"), _preset, LabelFor("Satellite / NORAD"), _query, ButtonFor("SEARCH", SearchAsync),
            ButtonFor("Browse all telemetry", BrowseCatalogAsync), _presetCount), 0, 0);
        selection.Controls.Add(Row(LabelFor("Telemetry transmitter"), _catalog, _frameCount, ButtonFor("View results", () => { _tabs.SelectedIndex = 1; return Task.CompletedTask; })), 0, 1);
        layout.Controls.Add(selection, 0, 0);
        layout.Controls.Add(Row(_profileSummary, _followPlayback, _plotRange, LabelFor("Zoom"), _zoom,
            ButtonFor("Reset view", () => { ResetSpectrumView(); return Task.CompletedTask; }), LabelFor("Right drag to pan")), 0, 1);
        _zoom.SelectedIndexChanged += (_, _) => RefreshVisibleSpectrum();
        var plots = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        plots.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
        plots.RowStyles.Add(new RowStyle(SizeType.Percent, 66));
        plots.Controls.Add(_spectrumPlot, 0, 0);
        plots.Controls.Add(_waterfall, 0, 1);
        layout.Controls.Add(plots, 0, 2);
        _frequencyScale.Dock = DockStyle.Fill;
        _frequencyScale.TextAlign = ContentAlignment.MiddleCenter;
        layout.Controls.Add(_frequencyScale, 0, 3);
        layout.Controls.Add(Row(_autoTune, LabelFor("Offset Hz"), _offset,
            ButtonFor("Scan selected range", () => RunOperationAsync(ScanReadyAsync))), 0, 4);
        _spectrumPlot.Paint += (_, e) => PaintSpectrum(e.Graphics);
        BindSpectrumNavigation(_spectrumPlot);
        BindSpectrumNavigation(_waterfall);
        _waterfall.Paint += (_, e) => PaintTuning(e.Graphics, _waterfall.ClientSize, includeProgress: !_followPlayback.Checked || _playbackSpectrum is null);
        _offset.ValueChanged += (_, _) => InvalidatePlots();
        _bandwidth.ValueChanged += (_, _) => InvalidatePlots();
        _conjugate.CheckedChanged += (_, _) => InvalidatePlots();
        page.Controls.Add(layout);
        return page;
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
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Size = new Size(800, 400), SplitterDistance = 200 };
        split.Panel1.Controls.Add(_frames);
        split.Panel1.Controls.Add(_qualityPlot);
        _qualityPlot.Paint += (_, e) => PaintQuality(e.Graphics);
        _fieldGrid.Columns.Add("Field", 170);
        _fieldGrid.Columns.Add("Value", 220);
        var detail = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(800, 200), SplitterDistance = 400 };
        detail.Panel1.Controls.Add(_fieldGrid);
        detail.Panel2.Controls.Add(_frameDetails);
        split.Panel2.Controls.Add(detail);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(Row(ButtonFor("History", ListJobsAsync), _history, _resultSummary), 0, 0);
        layout.Controls.Add(split, 0, 1);
        layout.Controls.Add(Row(LabelFor("Media products"), _products, ButtonFor("Save artifact", SaveArtifactAsync),
            ButtonFor("Export frames", () => SaveAsync("frames.jsonl")), ButtonFor("Export attempt details", () => SaveAsync("attempt.json"))), 0, 2);
        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildAdvanced()
    {
        var page = new TabPage("Advanced settings");
        var flow = ScrollPage(page);
        flow.Controls.Add(Row(LabelFor("Format"), _format, LabelFor("Sample rate"), _rate, _bigEndian, _swap,
            ButtonFor("Import / inspect", () => RunOperationAsync(InspectAsync))));
        flow.Controls.Add(Row(ButtonFor("Import metadata", ChooseMetadataAsync), LabelFor("UTC"), _utc, _conjugate));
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
