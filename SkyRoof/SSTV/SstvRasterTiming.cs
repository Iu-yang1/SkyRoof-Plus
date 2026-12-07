using System;
using VE3NEA.SkySSTV;

namespace SkyRoof.SSTV;

internal readonly record struct SstvRasterTiming(double LineMs, int Lines, double SyncAtMs, double SyncMs, double SyncHz)
{
    public static double HeaderMs(SstvTxModeProfile mode) => mode.Native != null ? SstvTones.VisHeaderMs :
        mode.Rgb is { } rgb ? SstvTones.VisHeaderMs + (rgb.Layout == SstvRgbTxLayout.Scottie ? 9 : 0) :
        mode.Extra?.HeaderMs ?? throw new ArgumentException("Unknown SSTV raster.");

    internal static int RenderedRows(SstvTxModeProfile mode, double renderedSeconds, SstvTxWaveOptions options)
    {
        var timing = For(mode);
        double nominalMs = renderedSeconds * 1000 / options.ClockScale;
        double rasterMs = Math.Max(0, nominalMs - HeaderMs(mode));
        int scans = (int)Math.Clamp(Math.Floor(rasterMs / timing.LineMs + 1e-9), 0, timing.Lines);
        return scans * mode.Height / timing.Lines;
    }

    public static SstvRasterTiming For(SstvTxModeProfile mode)
    {
        if (mode.Native is { } native)
        {
            var spec = SstvModes.Get(native);
            return new(spec.LinePeriodMs, spec.LineCount, 0, spec.SyncMs, 1200);
        }
        if (mode.Rgb is { } rgb)
            return new(rgb.LineMs, rgb.Height, rgb.Layout == SstvRgbTxLayout.Scottie ? 2 * rgb.ScanMs + 3 : 0,
                rgb.SyncMs, 1200);
        var extra = mode.Extra ?? throw new ArgumentException("Missing raster mode.");
        return new(extra.LineMs, extra.LineCount, 0, extra.SyncMs, extra.Narrow ? 1900 : 1200);
    }
}

internal sealed class SstvManualSyncAcquisition(SstvRasterTiming timing)
{
    private readonly SstvAfToneDiscriminator discriminator = new();
    private readonly double[] average = new double[24];
    private int averageIndex, averageCount;
    private double averageSum;
    private long position, runStart = -1, previousPulse = -1;
    private int runLength;
    private double runSum;
    public long? Push(ReadOnlySpan<float> af)
    {
        foreach (float sample in af)
        {
            double tone = discriminator.Process(sample);
            long now = position++;
            if (!discriminator.HasTone)
            {
                if (averageCount != 0)
                {
                    Array.Clear(average);
                    averageCount = averageIndex = 0;
                    averageSum = 0;
                }
                if (FinishPulse() is { } match) return match;
                continue;
            }
            averageSum += tone - average[averageIndex];
            average[averageIndex] = tone;
            if (++averageIndex == average.Length) averageIndex = 0;
            averageCount = Math.Min(averageCount + 1, average.Length);
            double hz = averageSum / averageCount;
            if (Math.Abs(hz - timing.SyncHz) <= (timing.SyncHz == 1900 ? 60 : 80))
            {
                if (runLength == 0) { runStart = now; runSum = 0; }
                runLength++;
                runSum += hz;
                continue;
            }
            long? anchor = FinishPulse();
            if (anchor.HasValue)
            {
                return anchor;
            }
        }
        return null;
    }

    private long? FinishPulse()
    {
        int length = runLength;
        runLength = 0;
        if (length < timing.SyncMs * 48 * .45 || length > timing.SyncMs * 48 * 1.7 ||
            Math.Abs(runSum / Math.Max(1, length) - timing.SyncHz) > 60)
            return null;
        long start = (long)Math.Round(runStart + (length - timing.SyncMs * 48) / 2 - 31);
        long prior = previousPulse;
        previousPulse = start;
        double period = timing.LineMs * 48;
        if (prior < 0 || Math.Abs(start - prior - period) > Math.Max(192, period * .008))
            return null;
        return Math.Max(0, start - (long)Math.Round(timing.SyncAtMs * 48));
    }
}
