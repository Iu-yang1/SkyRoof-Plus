using System.Numerics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MathNet.Numerics.IntegralTransforms;

namespace SkyRoof;

internal sealed record Q65SpectrumFrame(DateTimeOffset Utc, long Slot, float[] Levels);

internal static class Q65AfSpectrum
{
    public const int MaxHz = 4000;

    public static float[] Measure(float[] samples) => new Analyzer(samples.Length).Measure(samples);

    internal sealed class Analyzer
    {
        private readonly Complex[] bins;
        private readonly double[] window;

        internal Analyzer(int size)
        {
            bins = new Complex[size];
            window = new double[size];
            for (int n = 0; n < size; n++)
                window[n] = .5 - .5 * Math.Cos(2 * Math.PI * n / (size - 1));
        }

        internal float[] Measure(float[] samples)
        {
            for (int n = 0, count = bins.Length; n < count; n++)
                bins[n] = new Complex(samples[n] * window[n], 0);
            Fourier.Forward(bins, FourierOptions.Matlab);
            var levels = new float[MaxHz * bins.Length / 48000];
            for (int n = 0, count = levels.Length; n < count; n++)
                levels[n] = (float)(20 * Math.Log10(Math.Max(1e-10, 4 * bins[n].Magnitude / bins.Length)));
            return levels;
        }
    }
}

internal sealed class Q65Waterfall : Control
{
    private const int HistoryRows = 256;
    private const int ImageWidth = 1024;
    private readonly Bitmap image = new(ImageWidth, HistoryRows, PixelFormat.Format32bppArgb);
    private readonly int[] pixels = new int[ImageWidth];
    private readonly Q65SpectrumFrame?[] history = new Q65SpectrumFrame?[HistoryRows];
    private Q65SpectrumFrame FrameAt(int index) => history[index] ?? throw new InvalidOperationException("Missing occupied waterfall row.");
    private int newest = -1, count;
    private Q65ConsoleSettings settings = new();
    private float[]? spectrum;
    private int rxHz = 1500, txHz = 1500, tolerance = 100;
    private float occupied;
    private bool cumulative;
    private (DateTimeOffset Utc, int Seconds, float Hz, string Message)? selectedDecode;

    internal void HighlightDecode(DateTimeOffset utc, int seconds, float hz, string message)
    {
        selectedDecode = (utc, seconds, hz, message);
        Invalidate();
    }

    public Q65Waterfall()
    {
        DoubleBuffered = true;
        BackColor = Color.Black;
    }

    internal static double Span(int width, int binsPerPixel, int startHz) =>
        Math.Min(4000 - Math.Clamp(startHz, 0, 3900),
            Math.Max(100, width * Math.Clamp(binsPerPixel, 1, 16) * 48000.0 / 32768));

    internal int FrequencyAt(int x) => (int)Math.Round(Math.Clamp(settings.StartHz, 0, 3900) +
        Math.Clamp(x, 0, Math.Max(0, Width - 1)) * Span(Width, settings.BinsPerPixel, settings.StartHz) / Math.Max(1, Width - 1));

    private double X(double hz) => (hz - Math.Clamp(settings.StartHz, 0, 3900)) *
        Math.Max(1, Width - 1) / Span(Width, settings.BinsPerPixel, settings.StartHz);

    internal void Configure(Q65ConsoleSettings value, bool averageSpectrum)
    {
        settings = value;
        cumulative = averageSpectrum;
        Rebuild();
    }

    internal void SetMarkers(int rx, int tx, int ftol, float bandwidth)
    {
        if (rxHz == rx && txHz == tx && tolerance == ftol && occupied == bandwidth) return;
        rxHz = rx; txHz = tx; tolerance = ftol; occupied = bandwidth;
        Invalidate();
    }

    internal void Push(Q65SpectrumFrame frame)
    {
        if (newest >= 0 && FrameAt(newest).Utc >= frame.Utc) return;
        newest = (newest + 1) % HistoryRows;
        history[newest] = frame;
        count = Math.Min(count + 1, HistoryRows);
        WriteRow(newest, frame);
        UpdateSpectrum();
        Invalidate();
    }

    private float DisplayDb(float db, float floor) => settings.Flatten ? db - floor - 80 : db;

    private void WriteRow(int index, Q65SpectrumFrame frame)
    {
        float floor = settings.Flatten ? frame.Levels.OrderBy(v => v).ElementAt(frame.Levels.Length / 2) : 0;
        for (int x = 0; x < ImageWidth; x++)
        {
            double hz = Math.Clamp(settings.StartHz, 0, 3900) +
                x * Span(Width, settings.BinsPerPixel, settings.StartHz) / (ImageWidth - 1);
            int bin = Math.Clamp((int)Math.Round(hz * 32768 / 48000.0), 0, frame.Levels.Length - 1);
            double n = Math.Clamp((DisplayDb(frame.Levels[bin], floor) + 100) / Math.Clamp(settings.WaterfallContrast, 20, 120), 0, 1);
            int r, g, b;
            switch (settings.Palette)
            {
                case 1: r = g = b = (int)(255 * n); break;
                case 2: r = (int)(255 * n); g = (int)(255 * Math.Clamp(2 * n - .5, 0, 1)); b = (int)(100 * n); break;
                default: r = (int)(255 * Math.Clamp((n - .5) * 2, 0, 1)); g = (int)(255 * n); b = (int)(180 * Math.Clamp(n * 2, 0, 1)); break;
            }
            pixels[x] = unchecked((int)0xff000000) | (r << 16) | (g << 8) | b;
        }
        var bits = image.LockBits(new Rectangle(0, index, ImageWidth, 1), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try { Marshal.Copy(pixels, 0, bits.Scan0, ImageWidth); }
        finally { image.UnlockBits(bits); }
    }

    private void UpdateSpectrum()
    {
        if (newest < 0) return;
        var frame = FrameAt(newest);
        int n = cumulative ? Math.Min(count, Math.Clamp(settings.SpectrumAverage, 1, 32)) : 1;
        if (n == 1) { spectrum = frame.Levels; return; }
        var powers = new double[frame.Levels.Length];
        for (int age = 0; age < n; age++)
        {
            var levels = FrameAt((newest - age + HistoryRows) % HistoryRows).Levels;
            for (int b = 0, count = powers.Length; b < count; b++) powers[b] += Math.Pow(10, levels[b] / 10.0);
        }
        spectrum = powers.Select(p => (float)(10 * Math.Log10(Math.Max(1e-12, p / n)))).ToArray();
    }

    private void Rebuild()
    {
        for (int age = 0; age < count; age++)
        {
            int index = (newest - age + HistoryRows) % HistoryRows;
            WriteRow(index, FrameAt(index));
        }
        UpdateSpectrum();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // During construction WinForms can resize before field initialization.
        if (!Disposing && !IsDisposed && history != null && image != null) Rebuild();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 2 || Height < 30) return;
        int scale = Font.Height + 5;
        int plot = (Height - scale) * Math.Clamp(settings.SpectrumPercent, 0, 80) / 100;
        int waterfallHeight = Height - scale - plot;
        if (count > 0)
        {
            // Render the circular bitmap newest first, with two contiguous
            // source strips. Reversing the destination height flips rows.
            int first = Math.Min(count, newest + 1);
            int firstHeight = first * waterfallHeight / HistoryRows;
            int totalHeight = count * waterfallHeight / HistoryRows;
            DrawStrip(e.Graphics, newest - first + 1, first, scale + plot, firstHeight);
            DrawStrip(e.Graphics, HistoryRows - (count - first), count - first,
                scale + plot + firstHeight, totalHeight - firstHeight);
            using var divider = new Pen(Color.FromArgb(160, Color.White));
            for (int age = 0; age + 1 < count; age++)
            {
                var newer = FrameAt((newest - age + HistoryRows) % HistoryRows);
                var older = FrameAt((newest - age - 1 + HistoryRows) % HistoryRows);
                if (newer.Slot == older.Slot) continue;
                int y = scale + plot + age * waterfallHeight / HistoryRows;
                e.Graphics.DrawLine(divider, 0, y, Width, y);
                e.Graphics.DrawString(newer.Utc.ToString("HH:mm:ss"), Font, Brushes.White, 2, y);
            }
        }
        if (selectedDecode is { } selection)
        {
            float x = (float)X(selection.Hz);
            if (x >= 0 && x < Width)
            {
                int firstAge = -1, lastAge = -1;
                for (int age = 0; age < count; age++)
                {
                    var frame = FrameAt((newest - age + HistoryRows) % HistoryRows);
                    if (frame.Utc <= selection.Utc || frame.Utc > selection.Utc.AddSeconds(selection.Seconds)) continue;
                    if (firstAge < 0) firstAge = age;
                    lastAge = age;
                }
                if (firstAge >= 0)
                {
                    int top = scale + plot + firstAge * waterfallHeight / HistoryRows;
                    int bottom = scale + plot + (lastAge + 1) * waterfallHeight / HistoryRows;
                    e.Graphics.DrawLine(Pens.Gold, x, top, x, bottom);
                    e.Graphics.DrawString(selection.Message, Font, Brushes.Gold, Math.Min(x + 4, Math.Max(0, Width - 160)), top);
                }
            }
        }
        if (plot > 2 && spectrum is { Length: > 1 } levels)
        {
            var points = new PointF[Width];
            float floor = settings.Flatten ? levels.OrderBy(v => v).ElementAt(levels.Length / 2) : 0;
            for (int x = 0; x < Width; x++)
            {
                int bin = Math.Clamp((int)Math.Round(FrequencyAt(x) * 32768 / 48000.0), 0, levels.Length - 1);
                float normalized = Math.Clamp((DisplayDb(levels[bin], floor) + 100) / 100, 0, 1);
                points[x] = new PointF(x, scale + (1 - normalized) * (plot - 1));
            }
            e.Graphics.DrawLines(Pens.Lime, points);
        }
        for (int hz = ((settings.StartHz + 99) / 100) * 100; hz <= 4000; hz += 100)
        {
            double x = X(hz);
            if (x < 0 || x >= Width) continue;
            if (hz % 500 == 0 || Span(Width, settings.BinsPerPixel, settings.StartHz) < 1500)
                e.Graphics.DrawString(hz.ToString(), Font, Brushes.White, (float)x, 0);
            else e.Graphics.DrawLine(Pens.Gray, (float)x, scale - 4, (float)x, scale);
        }
        DrawMarker(e.Graphics, rxHz, rxHz + occupied, Color.Lime, scale);
        DrawMarker(e.Graphics, txHz, txHz + occupied, Color.Red, scale);
        using var tolPen = new Pen(Color.Gold) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
        foreach (int hz in new[] { rxHz - tolerance, rxHz + tolerance })
        {
            float x = (float)X(hz);
            if (x >= 0 && x < Width) e.Graphics.DrawLine(tolPen, x, scale, x, Height);
        }
    }

    private void DrawStrip(Graphics g, int sourceY, int rows, int y, int height)
    {
        if (rows <= 0 || height <= 0) return;
        var points = new Point[] { new(0, y + height), new(Width, y + height), new(0, y) };
        g.DrawImage(image, points, new Rectangle(0, sourceY, ImageWidth, rows), GraphicsUnit.Pixel);
    }

    private void DrawMarker(Graphics graphics, float first, float last, Color color, int top)
    {
        using var pen = new Pen(color, 1.5f);
        float x1 = (float)X(first), x2 = (float)X(last);
        graphics.DrawLine(pen, x1, top, x1, Height);
        if (last > first)
        {
            graphics.DrawLine(pen, x2, top, x2, top + 8);
            graphics.DrawLine(pen, x1, top + 8, x2, top + 8);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) image.Dispose();
        base.Dispose(disposing);
    }
}
