namespace SkyRoof.Remote.Foundation.Signals;

public sealed record ReplayAfcResult(IReadOnlyList<ReplayFrequencyPoint> Points, int LockedRows, int TotalRows,
    double SearchHz, double OccupiedHz, double MinimumPeakDb);

public sealed record ReplayAfcOptions(long First, long End, double NominalHz, ReplayFrequencyTrack? Prediction,
    bool Conjugate, double SearchHz, double OccupiedHz, double MinPeakDb, double FskDeviationHz = 0);

/// <summary>Offline spectral acquisition around an explicitly selected channel.
/// Uses an excess-power centroid within the expected occupied band plus search span.
/// This is a coarse signal-centering estimate, not a CRC or symbol lock indication.</summary>
public static class ReplayAfcEstimator
{
    public static ReplayAfcResult Estimate(IReplayIqSource reader, ReplayAfcOptions options, CancellationToken token = default, Action<int, int>? progress = null)
    {
        var (first, end, nominalHz, prediction, conjugate, searchHz, occupiedHz, minPeakDb, _) = options;
        if (!double.IsFinite(searchHz) || searchHz <= 0 || !double.IsFinite(occupiedHz) || occupiedHz <= 0 ||
            !double.IsFinite(nominalHz) || !double.IsFinite(minPeakDb) || minPeakDb <= 0)
            throw new ArgumentException("Invalid spectral AFC geometry.");
        int rate = reader.Format.SampleRate;
        int fft = 4096;
        while (fft < 16384 && rate / (double)fft > Math.Min(searchHz, occupiedHz) / 8) fft *= 2;
        int rows = (int)Math.Clamp(Math.Ceiling((end - first) / (double)rate), 1, 4096);
        var points = new List<ReplayFrequencyPoint>(rows + 2);
        int locked = 0, total = 0;
        double lastResidual = 0;
        int missed = 0;
        ReplaySpectrum.Scan(reader, new(first, end, fft, rows), row =>
        {
            long at = row.FirstSample + (row.EndSample - row.FirstSample) / 2;
            double baseHz = nominalHz + (prediction?.At(at) ?? 0);
            double sign = conjugate ? -1 : 1;
            double? observed = Center(row.Dbfs, rate, sign * baseHz, options);
            if (observed.HasValue)
            {
                lastResidual = Math.Clamp(sign * observed.Value - baseHz, -searchHz, searchHz);
                locked++;
                missed = 0;
            }
            else if (++missed > 2) lastResidual = 0;
            total++;
            progress?.Invoke(total, rows);
            points.Add(new(at, (prediction?.At(at) ?? 0) + lastResidual));
        }, token);
        if (locked == 0)
        {
            points.Clear();
            points.Add(new(first, prediction?.At(first) ?? 0));
            if (end > first) points.Add(new(end, prediction?.At(end) ?? 0));
        }
        else
        {
            var leading = points[0];
            if (leading.SampleIndex > first)
                points.Insert(0, new(first, leading.OffsetHz + (prediction?.At(first) ?? 0) -
                    (prediction?.At(leading.SampleIndex) ?? 0)));
            var trailing = points[^1];
            if (trailing.SampleIndex < end)
                points.Add(new(end, trailing.OffsetHz + (prediction?.At(end) ?? 0) -
                    (prediction?.At(trailing.SampleIndex) ?? 0)));
        }
        return new(points, locked, total, searchHz, occupiedHz, minPeakDb);
    }

    private static double? Center(float[] bins, int rate, double expected, ReplayAfcOptions options)
    {
        double search = options.SearchHz, occupied = options.OccupiedHz, threshold = options.MinPeakDb;
        double bin = rate / (double)bins.Length, half = occupied / 2 + search;
        int lo = (int)Math.Clamp(Math.Ceiling((expected - half) / bin + bins.Length / 2), 0, bins.Length - 1);
        int hi = (int)Math.Clamp(Math.Floor((expected + half) / bin + bins.Length / 2), 0, bins.Length - 1);
        if (hi - lo < 4) return null;
        var local = bins.AsSpan(lo, hi - lo + 1).ToArray();
        Array.Sort(local);
        // Lower quartile estimates noise even when the occupied spectrum fills half the search band.
        double floorDb = local[local.Length / 4];
        if (local[^1] - floorDb < threshold || local[^1] <= -179) return null;
        if (ReplayAutoTune.TryFskPair(bins, rate, new(options.FskDeviationHz, expected - search, expected + search,
            floorDb, Math.Max(12, threshold))) is double pair) return pair;
        double noise = Math.Pow(10, floorDb / 10), sum = 0, weighted = 0;
        for (int k = lo; k <= hi; k++)
        {
            double power = Math.Max(0, Math.Pow(10, bins[k] / 10.0) - 2 * noise);
            sum += power;
            weighted += power * ((k - bins.Length / 2) * bin);
        }
        if (sum <= 0) return null;
        double center = weighted / sum;
        return Math.Abs(center - expected) <= search ? center : null;
    }
}
