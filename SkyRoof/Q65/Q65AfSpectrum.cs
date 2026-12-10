using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace SkyRoof;

internal static class Q65AfSpectrum
{
    public const int MaxHz = 4000;

    public static float[] Measure(float[] samples)
    {
        var bins = new Complex[samples.Length];
        for (int i = 0; i < bins.Length; i++)
            bins[i] = new Complex(samples[i] * (.5 - .5 * Math.Cos(2 * Math.PI * i / (bins.Length - 1))), 0);
        Fourier.Forward(bins, FourierOptions.Matlab);
        int count = MaxHz * bins.Length / 48000;
        var levels = new float[count];
        for (int i = 0; i < count; i++)
            levels[i] = (float)(20 * Math.Log10(Math.Max(1e-10, 4 * bins[i].Magnitude / bins.Length)));
        return levels;
    }
}

internal sealed class Q65Waterfall : Control
{
    private readonly Bitmap image = new(512, 128);
    public Q65Waterfall() { DoubleBuffered = true; BackColor = Color.Black; }

    public void Push(float[] levels)
    {
        using var old = (Bitmap)image.Clone();
        using (var g = Graphics.FromImage(image))
            g.DrawImageUnscaled(old, 0, 1);
        for (int x = 0; x < image.Width; x++)
        {
            float db = levels[x * levels.Length / image.Width];
            double n = Math.Clamp((db + 100) / 80.0, 0, 1);
            image.SetPixel(x, 0, Color.FromArgb(
                (int)(255 * Math.Clamp((n - .5) * 2, 0, 1)),
                (int)(255 * n), (int)(180 * Math.Clamp(n * 2, 0, 1))));
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ClientSize.Width == 0 || ClientSize.Height < 20) return;
        e.Graphics.DrawImage(image, new Rectangle(0, 0, Width, Height - 20));
        for (int hz = 0; hz <= Q65AfSpectrum.MaxHz; hz += 1000)
        {
            int x = hz * (Width - 1) / Q65AfSpectrum.MaxHz;
            e.Graphics.DrawString(hz.ToString(), Font, Brushes.White,
                Math.Min(x, Math.Max(0, Width - 40)), Height - 20);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) image.Dispose();
        base.Dispose(disposing);
    }
}
