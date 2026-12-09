using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private void InvalidatePlots()
    {
        _spectrumPlot.Invalidate();
        _waterfall.Invalidate();
    }

    private void TunePlot(int x, int width)
    {
        if (_displaySpectrum is null || width <= 0) return;
        decimal hz = (x / (decimal)width - .5m) * _displaySpectrum.SampleRate;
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
        var reply = _displaySpectrum;
        if (reply is null || reply.Rows.Count == 0 || reply.FftSize < 2)
        {
            TextRenderer.DrawText(g, RemoteUi.Text("Open a recording to display spectrum"), Font,
                new Rectangle(Point.Empty, size), Color.LightSteelBlue,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var peak = new float[reply.FftSize];
        Array.Fill(peak, -180f);
        foreach (var row in reply.Rows)
            for (int i = 0; i < Math.Min(peak.Length, row.Dbfs.Count); i++)
                peak[i] = Math.Max(peak[i], row.Dbfs[i]);
        var points = new PointF[peak.Length];
        for (int i = 0; i < points.Length; i++)
            points[i] = new PointF(i * (size.Width - 1f) / (points.Length - 1),
                (float)((1 - Math.Clamp((peak[i] + 110) / 100, 0, 1)) * (size.Height - 1)));
        using var line = new Pen(Color.FromArgb(83, 217, 232), 1.2f);
        g.DrawLines(line, points);
        PaintTuning(g, size, includeProgress: false);
    }

    private void PaintTuning(Graphics g, Size size, bool includeProgress = true)
    {
        var reply = _displaySpectrum;
        if (reply is null || size.Width <= 0 || size.Height <= 0) return;
        double tuned = _autoTune.Checked && _currentJob is { HasAppliedOffsetHz: true } jobOffset && _info is not null && jobOffset.RecordingId == _info.Input.RecordingId ? jobOffset.AppliedOffsetHz : (double)_offset.Value;
        double hz = tuned * (_conjugate.Checked ? -1 : 1);
        float x = (float)(size.Width * (.5 + hz / reply.SampleRate));
        float bandwidth = (float)_bandwidth.Value / reply.SampleRate * size.Width;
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
