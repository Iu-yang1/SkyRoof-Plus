using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private readonly ComboBox _zoom = Choice("1×", "2×", "4×", "8×", "16×");
    private double _viewCenter = .5;
    private ReplaySpectrumReply? _playbackSpectrum;

    private (int First, int Count) ViewBins(ReplaySpectrumReply spectrum)
    {
        int count = Math.Clamp(spectrum.FftSize / (1 << Math.Max(0, _zoom.SelectedIndex)), 2, spectrum.FftSize);
        return (Math.Clamp((int)Math.Round(_viewCenter * spectrum.FftSize - count / 2.0), 0, spectrum.FftSize - count), count);
    }

    private void ResetSpectrumView()
    {
        _viewCenter = .5;
        _zoom.SelectedIndex = 0;
        RefreshVisibleSpectrum();
    }

    private void BindSpectrumNavigation(Control plot)
    {
        int dragX = 0;
        double dragCenter = .5;
        plot.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) TunePlot(e.X, plot.Width);
            if (e.Button == MouseButtons.Right)
            {
                dragX = e.X;
                dragCenter = _viewCenter;
                plot.Capture = true;
            }
        };
        plot.MouseMove += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || !plot.Capture || plot.Width <= 0 || ActiveSpectrum is not { } spectrum) return;
            var (_, count) = ViewBins(spectrum);
            double half = count / (2.0 * spectrum.FftSize);
            _viewCenter = Math.Clamp(dragCenter - (e.X - dragX) / (double)plot.Width * 2 * half, half, 1 - half);
            RefreshVisibleSpectrum();
        };
        plot.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) plot.Capture = false; };
    }

    private long _spectrumCursor;
    private long _lastPlotLabel;
    private bool _spectrumDrained;
    private bool _previewing;
    private readonly Queue<ReplaySpectrumLine> _pendingSpectrum = new();
    private long _nextPresentation, _lastArrival;

    private void ResetSpectrumQueue()
    {
        _pendingSpectrum.Clear();
        _nextPresentation = _lastArrival = 0;
    }

    private void PresentSpectrum()
    {
        if (_disposed || !_followPlayback.Checked || !Visible || _tabs.SelectedIndex != 0 ||
            _pendingSpectrum.Count == 0 || _playbackSpectrum is not { } viewport) return;
        long now = Environment.TickCount64;
        if (now < _nextPresentation) return;
        // A two-row reserve absorbs short disk/scheduler jitter. Drain on completion
        // or when no new row arrives; never synthesize a spectrum from missing IQ.
        if (_pendingSpectrum.Count <= 2 && !_spectrumDrained && now - _lastArrival < 100) return;
        _nextPresentation = _nextPresentation > 0 && now - _nextPresentation < 33 ? _nextPresentation + 33 : now + 33;
        int count = _pendingSpectrum.Count > 8 ? 2 : 1;
        while (count-- > 0 && _pendingSpectrum.TryDequeue(out var row))
        {
            viewport.Rows.Add(row);
            if (viewport.Rows.Count > ReplayWaterfallView.HistoryRows) viewport.Rows.RemoveAt(0);
        }
        RefreshVisibleSpectrum();
    }
    private ReplaySpectrumReply? ActiveSpectrum => _followPlayback.Checked && _playbackSpectrum is { Rows.Count: > 0 } ? _playbackSpectrum : _displaySpectrum;

    private void RefreshVisibleSpectrum()
    {
        if (ActiveSpectrum is not { } spectrum || spectrum.Rows.Count == 0) return;
        bool playback = _followPlayback.Checked && ReferenceEquals(spectrum, _playbackSpectrum);
        long now = Environment.TickCount64;
        if (!playback || now - _lastPlotLabel >= 250)
        {
            _lastPlotLabel = now;
            int visible = Math.Max(1, _waterfall.ClientSize.Height);
            int oldest = playback ? Math.Max(0, spectrum.Rows.Count - visible) : 0;
            _plotRange.Text = $"{RemoteUi.Text(playback ? "Playback" : "Overview")}: {spectrum.Rows[oldest].FirstSample / (double)spectrum.SampleRate:F1}–{spectrum.Rows[^1].EndSample / (double)spectrum.SampleRate:F1} s";
        }
        var (first, count) = ViewBins(spectrum);
        double lo = (first / (double)spectrum.FftSize - .5) * spectrum.SampleRate;
        double hi = ((first + count) / (double)spectrum.FftSize - .5) * spectrum.SampleRate;
        string scale = $"{lo:F0} Hz    ·    {(lo + hi) / 2:F0} Hz    ·    {hi:F0} Hz";
        if (_frequencyScale.Text != scale) _frequencyScale.Text = scale;
        RenderWaterfall(spectrum);
    }

    private async Task PollSpectrumAsync()
    {
        if (_disposed || _previewing || _spectrumDrained || !_followPlayback.Checked || !Visible || _tabs.SelectedIndex != 0 ||
            _info is not { } info || _currentJob is not { } job || job.RecordingId != info.Input.RecordingId ||
            job.SampleRate <= 0 || job.State == "Ready") return;
        _previewing = true;
        string attempt = job.AttemptId;
        try
        {
            var page = await _client.ReplayResultsAsync(new ReplayPageRequest
            { AttemptId = attempt, Stream = "spectrum", Cursor = _spectrumCursor }, _lifetime.Token);
            if (_disposed || _info != info || _attempt != attempt) return;
            if (page.Lines.Count == 0)
            {
                _spectrumDrained = !ActiveReplay(job);
                return;
            }
            var rows = await Task.Run(() => ParseSpectrumRows(page.Lines), _lifetime.Token);
            if (_disposed || _info != info || _attempt != attempt) return;
            _spectrumCursor = page.NextCursor;
            _playbackSpectrum ??= new ReplaySpectrumReply { SampleRate = job.SampleRate, FftSize = 1024 };
            foreach (var row in rows) _pendingSpectrum.Enqueue(row);
            // A long-hidden or overloaded display catches up to the newest real rows.
            while (_pendingSpectrum.Count > 64) _pendingSpectrum.Dequeue();
            _lastArrival = Environment.TickCount64;
        }
        catch (Exception error) when (error is Grpc.Core.RpcException or IOException or ArgumentException or InvalidOperationException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if (!_disposed && _followPlayback.Checked) _plotRange.Text = "Playback spectrum unavailable: " + error.Message;
        }
        finally { _previewing = false; }
    }

    private static List<ReplaySpectrumLine> ParseSpectrumRows(IEnumerable<string> lines)
    {
        var result = new List<ReplaySpectrumLine>();
        foreach (string line in lines)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(line);
                var root = doc.RootElement;
                var bins = root.GetProperty("bins").GetBytesFromBase64();
                if (bins.Length != 1024) continue;
                var row = new ReplaySpectrumLine { FirstSample = root.GetProperty("firstSample").GetInt64(),
                    EndSample = root.GetProperty("endSample").GetInt64() };
                row.Dbfs.AddRange(bins.Select(b => (float)b - 180));
                result.Add(row);
        }
        return result;
    }

    private void InvalidatePlots()
    {
        _spectrumPlot.Invalidate();
        _waterfall.Invalidate();
    }

    private void TunePlot(int x, int width)
    {
        if (ActiveSpectrum is not { } spectrum || width <= 0) return;
        var (first, count) = ViewBins(spectrum);
        decimal hz = ((first + x / (decimal)width * count) / spectrum.FftSize - .5m) * spectrum.SampleRate;
        if (_conjugate.Checked) hz = -hz;
        _autoTune.Checked = false;
        _offset.Value = Math.Clamp(hz, _offset.Minimum, _offset.Maximum);
    }

    private void PaintSpectrum(Graphics g)
    {
        var size = _spectrumPlot.ClientSize;
        g.Clear(_spectrumPlot.BackColor);
        if (size.Width < 2 || size.Height < 2) return;
        using var grid = new Pen(Color.FromArgb(38, 66, 88));
        for (int i = 1; i < 8; i++)
            g.DrawLine(grid, i * size.Width / 8f, 0, i * size.Width / 8f, size.Height);
        for (int i = 1; i < 5; i++)
            g.DrawLine(grid, 0, i * size.Height / 5f, size.Width, i * size.Height / 5f);
        var reply = ActiveSpectrum;
        if (reply is null || reply.Rows.Count == 0 || reply.FftSize < 2)
        {
            TextRenderer.DrawText(g, RemoteUi.Text("Open a recording to display spectrum"), Font,
                new Rectangle(Point.Empty, size), Color.LightSteelBlue,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var peak = new float[reply.FftSize];
        Array.Fill(peak, -180f);
        if (_followPlayback.Checked && ReferenceEquals(reply, _playbackSpectrum))
        {
            var row = reply.Rows[^1];
            for (int i = 0; i < Math.Min(peak.Length, row.Dbfs.Count); i++) peak[i] = row.Dbfs[i];
        }
        else
            foreach (var row in reply.Rows)
                for (int i = 0; i < Math.Min(peak.Length, row.Dbfs.Count); i++)
                    peak[i] = Math.Max(peak[i], row.Dbfs[i]);
        var (first, count) = ViewBins(reply);
        var points = new PointF[count];
        for (int i = 0; i < points.Length; i++)
            points[i] = new PointF(i * (size.Width - 1f) / (points.Length - 1),
                (float)((1 - Math.Clamp((peak[first + i] + 110) / 100, 0, 1)) * (size.Height - 1)));
        using var line = new Pen(Color.FromArgb(83, 217, 232), 1.2f);
        g.DrawLines(line, points);
        PaintTuning(g, size, includeProgress: false);
    }

    private void PaintTuning(Graphics g, Size size, bool includeProgress = true)
    {
        var reply = ActiveSpectrum;
        if (reply is null || size.Width <= 0 || size.Height <= 0) return;
        double tuned = _autoTune.Checked && _currentJob is { HasAppliedOffsetHz: true } jobOffset && _info is not null && jobOffset.RecordingId == _info.Input.RecordingId ? jobOffset.AppliedOffsetHz : (double)_offset.Value;
        double hz = tuned * (_conjugate.Checked ? -1 : 1);
        var (firstBin, count) = ViewBins(reply);
        float x = (float)(size.Width * ((.5 + hz / reply.SampleRate) * reply.FftSize - firstBin) / count);
        float bandwidth = (float)_bandwidth.Value / reply.SampleRate * reply.FftSize / count * size.Width;
        if (bandwidth > 0)
        {
            using var fill = new SolidBrush(Color.FromArgb(48, 255, 206, 84));
            g.FillRectangle(fill, x - bandwidth / 2, 0, bandwidth, size.Height);
        }
        using var cursor = new Pen(Color.FromArgb(255, 206, 84), 1.5f);
        g.DrawLine(cursor, x, 0, x, size.Height);
        if (!includeProgress || _info is null || _currentJob is not { } job ||
            job.RecordingId != _info.Input.RecordingId || reply.Rows.Count == 0) return;
        long first = reply.Rows[0].FirstSample, end = reply.Rows[^1].EndSample;
        if (job.SamplesConsumed < first || job.SamplesConsumed > end || end <= first) return;
        float y = size.Height * (job.SamplesConsumed - first) / (float)(end - first);
        using var position = new Pen(Color.FromArgb(235, 235, 235), 1);
        g.DrawLine(position, 0, y, size.Width, y);
    }
}
