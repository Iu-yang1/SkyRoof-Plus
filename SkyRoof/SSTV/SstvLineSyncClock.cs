using System;
using System.Collections.Generic;
using System.Linq;

namespace SkyRoof.SSTV;

public readonly record struct SstvSyncClockSnapshot(int Observations, double PhaseSamples, double ClockPpm, double RmsSamples)
{
    public bool Locked => Observations >= 16 && RmsSamples <= 48;
}

internal sealed class SstvLineSyncClock(double nominalLineSamples)
{
    private readonly Queue<(int Line, double Sample)> points = new();
    public SstvSyncClockSnapshot Snapshot { get; private set; }

    public bool Observe(int line, double syncSample)
    {
        if (!double.IsFinite(syncSample) || line < 0) return false;
        if (points.Count > 0 && line <= points.Last().Line) return false;
        if (points.Count >= 4)
        {
            double predicted = Predict(line);
            if (Math.Abs(syncSample - predicted) > 192) return false;
        }
        points.Enqueue((line, syncSample));
        if (points.Count > 512) points.Dequeue();
        Fit();
        return true;
    }

    public double Predict(int line) => Snapshot.PhaseSamples +
        line * nominalLineSamples * (1 + Snapshot.ClockPpm / 1e6);

    private void Fit()
    {
        double xMean = points.Average(p => p.Line);
        double yMean = points.Average(p => p.Sample);
        double xx = 0, xy = 0;
        foreach (var point in points)
        {
            double x = point.Line - xMean;
            xx += x * x;
            xy += x * (point.Sample - yMean);
        }
        double slope = xx > 0 ? xy / xx : nominalLineSamples;
        double ppm = (slope / nominalLineSamples - 1) * 1e6;
        if (Math.Abs(ppm) > 2000)
        {
            slope = nominalLineSamples;
            ppm = 0;
        }
        double phase = yMean - slope * xMean;
        double rms = Math.Sqrt(points.Average(p => Math.Pow(p.Sample - phase - slope * p.Line, 2)));
        Snapshot = new(points.Count, phase, ppm, rms);
    }
}

internal readonly record struct SstvSyncMeasurement(double PhaseSamples, double FrequencyErrorHz);

internal static class SstvLineSyncMeasurement
{
    public static SstvSyncMeasurement? Measure(ReadOnlySpan<float> line, SstvRasterTiming timing)
    {
        if (timing.SyncMs < 4 || line.Length < 96) return null;
        int syncStart = (int)Math.Round(timing.SyncAtMs * 48);
        int syncLength = (int)Math.Round(timing.SyncMs * 48);
        int end = syncStart + syncLength;
        int from = Math.Max(0, syncStart - 144);
        int to = Math.Min(line.Length, end + 192);
        if (to - from < 48) return null;
        double sum = 0;
        const int smoothing = 24;
        double tolerance = timing.SyncHz == 1900 ? 70 : 115;
        int run = 0, bestLength = 0, bestEnd = 0;
        double runSum = 0, bestSum = 0;
        for (int i = from; i < to; i++)
        {
            sum += line[i];
            if (i >= from + smoothing) sum -= line[i - smoothing];
            if (i < from + smoothing - 1) continue;
            double hz = sum / smoothing;
            if (Math.Abs(hz - timing.SyncHz) <= tolerance)
            {
                run++;
                runSum += hz;
            }
            else
            {
                if (run > bestLength)
                {
                    bestLength = run;
                    bestSum = runSum;
                    bestEnd = i;
                }
                run = 0;
                runSum = 0;
            }
        }
        if (run > bestLength) { bestLength = run; bestSum = runSum; bestEnd = to; }
        if (bestLength < .4 * syncLength || bestLength > 1.5 * syncLength) return null;
        double error = bestSum / bestLength - timing.SyncHz;
        if (Math.Abs(error) > Math.Min(100, tolerance)) return null;
        return new(bestEnd - end - 14, error);
    }
}
