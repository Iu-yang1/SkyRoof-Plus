using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SkyRoof.SSTV;

internal sealed class SstvSyncTraceView : Control
{
    private readonly Queue<SstvSyncClockSnapshot> points = new();
    public SstvSyncTraceView() { DoubleBuffered = true; BackColor = Color.FromArgb(28, 32, 40); }
    public void Append(SstvSyncClockSnapshot snapshot)
    {
        if (snapshot.Observations == 0) return;
        if (points.Count > 0 && snapshot.Observations < points.Last().Observations) points.Clear();
        points.Enqueue(snapshot);
        while (points.Count > 160) points.Dequeue();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var text = new SolidBrush(Color.White);
        using var pen = new Pen(Color.LightGreen, 1.5f);
        e.Graphics.DrawString("Clock ppm (fit)", Font, text, 4, 2);
        e.Graphics.DrawString("+1000", Font, text, 4, 20);
        e.Graphics.DrawString("-1000", Font, text, 4, Height - 18);
        if (points.Count < 2) return;
        var trace = points.Select((p, i) => new PointF(48 + i * Math.Max(1, Width - 53) / 159f,
            20 + (float)(1 - Math.Clamp(p.ClockPpm, -1000, 1000) / 1000) * Math.Max(1, Height - 36) / 2)).ToArray();
        e.Graphics.DrawLines(pen, trace);
    }
}
