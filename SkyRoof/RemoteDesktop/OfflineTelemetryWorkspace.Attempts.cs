using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private ReplayJob[] TransportTargets => _transportJobs.Any(ActiveReplay) || _transportJobs.Any(j => j.AttemptId == _attempt)
        ? _transportJobs : _currentJob is { } current ? [current] : [];

    private string[] _transportIds = [];
    private ReplayJob[] _transportJobs = [];
    private static bool ActiveReplay(ReplayJob job) => job.State is "Ready" or "Running" or "Paused" or "Cancelling" or "Finalizing";

    private void SetTransport(IEnumerable<ReplayJob> jobs)
    {
        _transportJobs = jobs.ToArray();
        _transportIds = _transportJobs.Select(j => j.AttemptId).ToArray();
        RefreshCommands();
    }

    private ReplayStart BuildRequest(bool segments = false)
    {
        var range = segments ? (First: 0L, End: 0L) : Range();
        var profile = CurrentProfile();
        if (profile.NoradId <= 0) throw new ArgumentException("Choose a satellite or preset");
        profile.Input = "iq-cf32"; profile.KissPort = 0; profile.UploadSatnogs = false;
        var request = new ReplayStart
        {
            Input = Input(), Profile = profile, FirstSample = range.First, EndSample = range.End,
            AfcSearchHz = (double)_afcSearch.Value, AfcMinPeakDb = (double)_afcConfidence.Value,
            AutoTune = _autoTune.Checked, OffsetHz = (double)_offset.Value, Conjugate = _conjugate.Checked, RecordingStartUtc = _utc.Text.Trim(),
            Speed = _speed.Text == "MAX" ? 0 : double.Parse(_speed.Text, CultureInfo.InvariantCulture)
        };
        if (segments) request.ClearEndSample();
        if (_bandwidth.Value > 0) request.BandwidthHz = (double)_bandwidth.Value;
        request.FrequencyTrack.AddRange(_frequencyKnots.Select(k => k.Clone()));
        if (_historicalConfig is not null) request.HistoricalDoppler = _historicalConfig.Clone();
        return request;
    }

    private async Task StartAsync(CancellationToken token)
    {
        _autoRecoveryJobs = [];
        _followPlayback.Checked = true;
        if (_segmentsList.Items.Count > 0) { await StartSegmentsAsync(token); return; }
        if (_info is null) await InspectAsync(token);
        var request = BuildRequest();
        var job = await _client.StartReplayAsync(request, token);
        RememberSeekRequest(request, job);
        _history.Items.Add(new JobChoice(job));
        SelectAttempt(job.AttemptId);
        SetTransport([job]);
        ShowJob(job);
    }

    private async Task StartBatchAsync(CancellationToken token)
    {
        _autoRecoveryJobs = [];
        _followPlayback.Checked = true;
        var request = new ReplayBatchRequest { SessionId = Guid.NewGuid().ToString("N") };
        var template = BuildRequest();
        foreach (string item in _batchOffsets.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var attempt = template.Clone();
            attempt.OffsetHz = double.Parse(item, CultureInfo.InvariantCulture);
            attempt.AutoTune = false;
            request.Attempts.Add(attempt);
        }
        var reply = await _client.StartReplayBatchAsync(request, token);
        var jobs = reply.Entries.Where(e => e.Job is not null).Select(e => e.Job).ToArray();
        _batchIds = jobs.Select(j => j.AttemptId).ToArray();
        SetTransport(jobs);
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
        var table = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
        foreach (string column in new[] { "Satellite", "Offset Hz", "CRC OK", "CRC FAIL", "Unverified", "SNR (dB)", "Media products", "State" })
            table.Columns.Add(RemoteUi.Text(column), 100);
        foreach (var item in result.Comparisons)
            table.Items.Add(new ListViewItem([item.Job.Satellite, item.OffsetHz.ToString("F1"), item.VerifiedCount.ToString(),
                item.FailedCrcCount.ToString(), item.UnverifiedCount.ToString(), item.HasMeanVerifiedSnrDb ? item.MeanVerifiedSnrDb.ToString("F1") : "—",
                item.ProductCount.ToString(), RemoteUi.Text(item.Job.State)]));
        dialog.Controls.Add(table);
        dialog.ShowDialog(this);
    }

    private async Task ExportMergedFramesAsync(CancellationToken token)
    {
        var ids = _batchIds.Length > 0 ? _batchIds : _attempt.Length > 0 ? new[] { _attempt } : [];
        if (ids.Length == 0) throw new InvalidOperationException("No replay attempts selected.");
        var merge = new ReplayVerifiedFrameMerge();
        foreach (string id in ids.Distinct())
        {
            var job = await _client.ReplayStatusAsync(id, token);
            if (ActiveReplay(job)) throw new InvalidOperationException("Complete or stop the grouped attempts before exporting.");
            long cursor = 0;
            while (true)
            {
                var page = await _client.ReplayResultsAsync(new ReplayPageRequest { AttemptId = id, Stream = "frames", Cursor = cursor }, token);
                foreach (string line in page.Lines) merge.Add(id, line);
                if (page.NextCursor <= cursor) break;
                cursor = page.NextCursor;
            }
        }
        using var dialog = new SaveFileDialog { FileName = "merged-verified-frames.jsonl", Filter = "JSON Lines|*.jsonl" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await File.WriteAllLinesAsync(dialog.FileName, merge.Export(), token);
        _status.Text = $"{merge.Count} merged CRC-verified frames";
    }

    private async Task ControlAsync(string operation)
    {
        var targets = TransportTargets.Where(j => operation switch
        {
            "pause" => j.State == "Running",
            "resume" => j.State == "Paused",
            "stop" => j.State is "Ready" or "Running" or "Paused",
            _ => false
        }).Select(j => j.AttemptId).ToArray();
        var jobs = await Task.WhenAll(targets.Select(id => _client.ControlReplayAsync(
            new ReplayControl { AttemptId = id, Operation = operation }, _lifetime.Token)));
        _transportJobs = _transportJobs.Select(j => jobs.FirstOrDefault(v => v.AttemptId == j.AttemptId) ?? j).ToArray();
        var selected = jobs.FirstOrDefault(j => j.AttemptId == _attempt);
        if (selected is not null) ShowJob(selected);
        RefreshCommands();
    }

    private async Task ListJobsAsync()
    {
        var result = await _client.ListReplayJobsAsync(_lifetime.Token);
        _history.Items.Clear();
        foreach (var job in result.Jobs) _history.Items.Add(new JobChoice(job));
        _history.SelectedItem = _history.Items.Cast<JobChoice>().FirstOrDefault(item => item.Job.AttemptId == _attempt);
    }

    private void SelectAttempt(string id)
    {
        if (_attempt != id) _pendingSeekSeconds = null;
        _attempt = id;
        _history.SelectedItem = _history.Items.Cast<JobChoice>().FirstOrDefault(item => item.Job.AttemptId == id);
        _currentJob = null;
        _playbackSpectrum = null;
        ResetSpectrumQueue();
        _spectrumCursor = 0;
        _spectrumDrained = false;
        RefreshVisibleSpectrum();
        _validFrames = _invalidFrames = _unverifiedFrames = 0;
        UpdateFrameCount();
        RefreshCommands();
        _frameCursor = _productCursor = 0;
        ClearFrameIndex(); _products.Items.Clear();
        _overviewFields.Items.Clear(); _frameSignalDetails.Clear(); _qualityPlot.Invalidate(); _eventTrack.Invalidate();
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
            var transportIds = _transportIds;
            if (transportIds.Length > 0)
            {
                var polled = await Task.WhenAll(transportIds.Select(key => key == id ? Task.FromResult(job) : _client.ReplayStatusAsync(key, _lifetime.Token)));
                if (id != _attempt || _disposed || !ReferenceEquals(transportIds, _transportIds)) return;
                _transportJobs = polled;
            }
            ShowJob(job);
            await PollResultsAsync(id);
            await PollAutoRecoveryAsync();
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
        _frames.BeginUpdate();
        try
        {
            foreach (string line in frames.Lines) AddFrame(line);
            _frames.VirtualListSize = _frameRows.Count;
        }
        finally { _frames.EndUpdate(); }
        UpdateFrameCount();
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
        _currentJob = job;
        string state = RemoteUi.Text(job.State);
        _status.Text = $"{job.Satellite} · {state}" + (job.HasAppliedOffsetHz ? $" · {job.AppliedOffsetHz:F1} Hz ({RemoteUi.Text(job.TuningBasis)})" : "") + (job.Detail.Length > 0 ? " · " + job.Detail : "");
        if (job.SampleRate > 0) _timeDisplay.Text = $"{job.SamplesConsumed / (double)job.SampleRate:F1} / {job.EndSample / (double)job.SampleRate:F1} s";
        RefreshCommands();
        InvalidatePlots();
        var transport = TransportTargets;
        if (transport.Length > 1)
        {
            double total = transport.Sum(j => (double)Math.Max(0, j.EndSample - j.FirstSample) / Math.Max(1, j.SampleRate));
            double consumed = transport.Sum(j => (double)Math.Clamp(j.SamplesConsumed - j.FirstSample, 0, Math.Max(0, j.EndSample - j.FirstSample)) / Math.Max(1, j.SampleRate));
            _progress.Value = (int)(1000 * Math.Clamp(consumed / Math.Max(.001, total), 0, 1));
            _timeDisplay.Text = $"{consumed:F1} / {total:F1} s · {transport.Count(ActiveReplay)} active / {transport.Length}";
            return;
        }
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
            _spectrumTimer.Dispose();
            _operation?.Cancel();
            _lifetime.Cancel();
            _waterfall.Clear();
            _frameSpool.Dispose();
            _lifetime.Dispose();
        }
        base.Dispose(disposing);
    }

    private static string CatalogDisplayName(CatalogTransmitter transmitter) =>
        transmitter.Telemetry is { DecoderProtocol: "unne1b", Modulation: "FSK" }
            ? transmitter.Description.Replace("BPSK", "FSK", StringComparison.OrdinalIgnoreCase)
            : transmitter.Description;

    private sealed record CatalogChoice(CatalogSatellite Satellite, CatalogTransmitter Transmitter)
    {
        public override string ToString() => $"{CatalogDisplayName(Transmitter)} · {Transmitter.Link?.DownlinkLowHz / 1e6:F5} MHz · {Transmitter.Telemetry?.Modulation} {Transmitter.Telemetry?.Baud:G} Bd";
    }
    private sealed record JobChoice(ReplayJob Job)
    {
        public override string ToString() => $"{Job.Satellite} · {RemoteUi.Text(Job.State)} · {Job.StartedUtc}";
    }
}
