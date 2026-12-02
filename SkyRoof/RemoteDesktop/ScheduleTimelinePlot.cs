using System.Drawing.Drawing2D;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed class ScheduleTimelinePlot : Control
{
    private SkyRoof.Remote.Ipc.ScheduledPass[] passes = [];
    private string active = "", preselected = "", prepositioned = "";
    private long origin;
    private double duration = 3600000;
    private double viewStart, viewSpan = 3600000;
    private int? dragX;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string SelectedId { get; set; } = "";

    public ScheduleTimelinePlot()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(22, 29, 37);
        ForeColor = Color.Gainsboro;
    }

    internal void SetPasses(SkyRoof.Remote.Ipc.ScheduledPass[] value, string activeId, string preselectedId, string prepositionedId)
    {
        passes = value;
        active = activeId;
        preselected = preselectedId;
        prepositioned = prepositionedId;
        origin = passes.Length == 0 ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : passes.Min(p => p.StartUtcMs);
        duration = passes.Length == 0 ? 3600000 : Math.Max(60000, passes.Max(p => p.EndUtcMs) - origin);
        viewStart = 0;
        viewSpan = duration;
        SelectedId = "";
        Invalidate();
    }

    private Rectangle PlotArea => new(52, 20, Math.Max(1, Width - 72), Math.Max(1, Height - 66));
    private float X(long utc, Rectangle area) => area.Left + (float)((utc - origin - viewStart) / viewSpan * area.Width);
    private float Y(double elevation, Rectangle area) => area.Bottom - (float)(Math.Clamp(elevation, 0, 90) / 90 * area.Height);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var area = PlotArea;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var grid = new Pen(Color.FromArgb(65, 78, 91));
        using var label = new SolidBrush(ForeColor);
        for (int el = 0; el <= 90; el += 30)
        {
            float y = Y(el, area);
            e.Graphics.DrawLine(grid, area.Left, y, area.Right, y);
            e.Graphics.DrawString($"{el}°", Font, label, 4, y - 8);
        }
        for (int tick = 0; tick <= 4; tick++)
        {
            long utc = origin + (long)(viewStart + viewSpan * tick / 4);
            float x = X(utc, area);
            e.Graphics.DrawLine(grid, x, area.Top, x, area.Bottom);
            e.Graphics.DrawString(DateTimeOffset.FromUnixTimeMilliseconds(utc).ToString("MM-dd HH:mm"), Font, label,
                Math.Min(x, area.Right - 78), area.Bottom + 7);
        }
        var state = e.Graphics.Save();
        e.Graphics.SetClip(area);
        foreach (var pass in passes.Where(p => p.EndUtcMs >= origin + viewStart && p.StartUtcMs <= origin + viewStart + viewSpan))
            DrawPass(e.Graphics, pass, area);
        e.Graphics.Restore(state);
        if (passes.Length == 0) e.Graphics.DrawString("No scheduled passes", Font, label, area.Left + 10, area.Top + 10);
    }

    private void DrawPass(Graphics g, SkyRoof.Remote.Ipc.ScheduledPass pass, Rectangle area)
    {
        var color = pass.Id == active ? Color.LightGreen : pass.Id == prepositioned ? Color.Orange :
            pass.Id == preselected ? Color.Gold : Color.SkyBlue;
        bool selected = pass.Id == SelectedId;
        using var pen = new Pen(color, selected ? 3 : 1.5f);
        using var brush = new SolidBrush(color);
        var points = pass.SkyPath.Where(p => double.IsFinite(p.ElevationDegrees))
            .OrderBy(p => p.UtcMilliseconds)
            .Select(p => new PointF(X(p.UtcMilliseconds, area), Y(p.ElevationDegrees, area))).ToArray();
        if (points.Length > 1)
            g.DrawLines(pen, points);
        else
        {
            pen.DashStyle = DashStyle.Dot;
            g.DrawLine(pen, X(pass.StartUtcMs, area), area.Bottom - 5, X(pass.EndUtcMs, area), area.Bottom - 5);
        }
        float x = X(pass.StartUtcMs, area);
        float y = points.Length > 1 ? Math.Max(area.Top, points.Min(p => p.Y) - Font.Height) : area.Bottom - Font.Height - 8;
        g.DrawString(pass.Label, Font, brush, Math.Max(area.Left, x), y);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var area = PlotArea;
        double fraction = Math.Clamp((e.X - area.Left) / (double)area.Width, 0, 1);
        double anchor = viewStart + fraction * viewSpan;
        viewSpan = Math.Clamp(viewSpan * (e.Delta > 0 ? .75 : 1.333333), 60000, duration);
        viewStart = Math.Clamp(anchor - fraction * viewSpan, 0, duration - viewSpan);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) { dragX = e.X; Capture = true; Focus(); }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragX is not int x) return;
        viewStart = Math.Clamp(viewStart - (e.X - x) * viewSpan / PlotArea.Width, 0, duration - viewSpan);
        dragX = e.X;
        Invalidate();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) dragX = null;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        dragX = null;
        Capture = false;
    }
}
