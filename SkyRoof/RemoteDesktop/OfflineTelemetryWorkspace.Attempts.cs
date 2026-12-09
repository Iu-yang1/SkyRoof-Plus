using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private ReplayStart BuildRequest(bool segments = false)
    {
        var range = segments ? (First: 0L, End: 0L) : Range();
        var profile = JsonParser.Default.Parse<TelemetryRxConfiguration>(_profile.Text);
        if (profile.NoradId <= 0) throw new ArgumentException("Choose a satellite or preset");
        profile.Input = "iq-cf32"; profile.KissPort = 0; profile.UploadSatnogs = false;
        var request = new ReplayStart
        {
            Input = Input(), Profile = profile, FirstSample = range.First, EndSample = range.End,
            AfcSearchHz = (double)_afcSearch.Value, AfcMinPeakDb = (double)_afcConfidence.Value,
            OffsetHz = (double)_offset.Value, Conjugate = _conjugate.Checked, RecordingStartUtc = _utc.Text.Trim(),
            Speed = _speed.Text == "MAX" ? 0 : double.Parse(_speed.Text, CultureInfo.InvariantCulture)
        };
        if (segments) request.ClearEndSample();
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
        if (_info is null) await InspectAsync(token);
        var job = await _client.StartReplayAsync(BuildRequest(), token);
        _history.Items.Add(new JobChoice(job));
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

    private Task AddSegmentAsync()
    {
        if (_info is null) throw new InvalidOperationException("Inspect recording first.");
        var manifest = JsonParser.Default.Parse<ReplayInput>("{\"segments\":" + _segments.Text + "}");
        manifest.Segments.Add(new ReplaySegmentInput { Input = Input(), StartUtc = _utc.Text.Trim() });
        using var json = JsonDocument.Parse(JsonFormatter.Default.Format(manifest));
        _segments.Text = JsonSerializer.Serialize(json.RootElement.GetProperty("segments"), new JsonSerializerOptions { WriteIndented = true });
        return Task.CompletedTask;
    }

    private async Task StartSegmentsAsync(CancellationToken token)
    {
        var request = BuildRequest(segments: true);
        request.Input = JsonParser.Default.Parse<ReplayInput>("{\"format\":\"segments\",\"segments\":" + _segments.Text + "}");
        var reply = await _client.StartReplaySegmentsAsync(request, token);
        var jobs = reply.Entries.Where(e => e.Job is not null).Select(e => e.Job).ToArray();
        _batchIds = jobs.Select(j => j.AttemptId).ToArray();
        foreach (var job in jobs) _history.Items.Add(new JobChoice(job));
        if (_batchIds.Length > 0) SelectAttempt(_batchIds[0]);
        _status.Text = string.Join("; ", reply.Entries.Where(e => e.Error.Length > 0).Select(e => e.Error));
    }

    private Task AddAricaAttemptAsync()
    {
        if (_attempt.Length > 0)
            _aricaIds.Text = string.Join(",", _aricaIds.Text.Split(',', StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries).Append(_attempt).Distinct(StringComparer.Ordinal));
        return Task.CompletedTask;
    }

    private async Task RecoverAricaAsync(CancellationToken token)
    {
        var request = new ReplayAricaRecoveryRequest();
        request.AttemptIds.AddRange(_aricaIds.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var job = await _client.RecoverAricaAsync(request, token);
        _history.Items.Add(new JobChoice(job));
        SelectAttempt(job.AttemptId);
        ShowJob(job);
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
        _history.SelectedItem = _history.Items.Cast<JobChoice>().FirstOrDefault(item => item.Job.AttemptId == _attempt);
    }

    private void SelectAttempt(string id)
    {
        _attempt = id;
        _history.SelectedItem = _history.Items.Cast<JobChoice>().FirstOrDefault(item => item.Job.AttemptId == id);
        _currentJob = null;
        _validFrames = _invalidFrames = _unverifiedFrames = 0;
        UpdateFrameCount();
        RefreshCommands();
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
        _frames.BeginUpdate();
        try { foreach (string line in frames.Lines) AddFrame(line); }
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
        _status.Text = $"{job.Satellite} · {state}" + (job.Detail.Length > 0 ? " · " + job.Detail : "");
        if (job.SampleRate > 0) _timeDisplay.Text = $"{job.SamplesConsumed / (double)job.SampleRate:F1} / {job.EndSample / (double)job.SampleRate:F1} s";
        RefreshCommands();
        InvalidatePlots();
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
