using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal class ReplayBufferedPlot : Control
{
    internal ReplayBufferedPlot()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
}

/// <summary>Reusable full-bin raster. New rows enter a circular bitmap; zoom and pan
/// change only the source rectangle. Playback uses one physical pixel per row.</summary>
internal sealed class ReplayWaterfallView : ReplayBufferedPlot
{
    internal const int HistoryRows = 512;
    private Bitmap? _raster;
    private ReplaySpectrumReply? _source;
    private int _head, _used, _first, _count;
    private long _lastEnd = -1;
    private bool _playback;
    private int[] _pixels = [];

    internal void Clear()
    {
        _raster?.Dispose();
        _raster = null;
        _source = null;
        _lastEnd = -1;
        _head = _used = 0;
        Invalidate();
    }

    internal void UpdateRows(ReplaySpectrumReply spectrum, bool playback, int first, int count)
    {
        int height = playback ? HistoryRows : spectrum.Rows.Count;
        if (height == 0 || spectrum.FftSize <= 0) return;
        bool reset = !ReferenceEquals(_source, spectrum) || _playback != playback ||
            _raster is null || _raster.Width != spectrum.FftSize || _raster.Height != height;
        _first = first; _count = count;
        if (reset)
        {
            Clear();
            _source = spectrum;
            _playback = playback;
            _raster = new Bitmap(spectrum.FftSize, height, PixelFormat.Format32bppArgb);
            _pixels = new int[spectrum.FftSize];
        }
        foreach (var row in spectrum.Rows)
        {
            if (playback && row.EndSample <= _lastEnd) continue;
            if (!playback && !reset) break;
            int y = playback ? (_head = (_head + height - 1) % height) : _used;
            WriteRow(row, y);
            _lastEnd = row.EndSample;
            _used = Math.Min(height, _used + 1);
        }
        Invalidate();
    }

    private void WriteRow(ReplaySpectrumLine row, int y)
    {
        var bitmap = _raster ?? throw new InvalidOperationException("Missing waterfall raster.");
        for (int x = 0; x < _pixels.Length; x++)
        {
            double v = Math.Clamp(((x < row.Dbfs.Count ? row.Dbfs[x] : -180) + 110) / 100, 0, 1);
            _pixels[x] = Color.FromArgb((int)(255 * Math.Max(0, (v - .55) / .45)),
                (int)(255 * Math.Max(0, (v - .25) / .75)), (int)(255 * Math.Min(1, v * 2))).ToArgb();
        }
        var bits = bitmap.LockBits(new Rectangle(0, y, bitmap.Width, 1), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        try { Marshal.Copy(_pixels, 0, bits.Scan0, _pixels.Length); }
        finally { bitmap.UnlockBits(bits); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        if (_raster is { } bitmap && _used > 0 && _count > 0 && Width > 0 && Height > 0)
        {
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            if (_playback)
            {
                int visible = Math.Min(_used, Height);
                int top = Math.Min(visible, bitmap.Height - _head);
                Draw(0, _head, top, top);
                if (visible > top) Draw(top, 0, visible - top, visible - top);
            }
            else Draw(0, 0, _used, Height);
            void Draw(int y, int sourceY, int sourceHeight, int targetHeight) =>
                e.Graphics.DrawImage(bitmap, new Rectangle(0, y, Width, targetHeight),
                    new Rectangle(_first, sourceY, _count, sourceHeight), GraphicsUnit.Pixel);
        }
        base.OnPaint(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _raster?.Dispose();
        base.Dispose(disposing);
    }
}
