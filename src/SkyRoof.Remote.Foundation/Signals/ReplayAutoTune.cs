namespace SkyRoof.Remote.Foundation.Signals;

public sealed record ReplayAutoTuneOptions(long First, long End, double FallbackHz, double CarrierHz,
    double OccupiedHz, bool Conjugate, double FskDeviationHz = 0);
public sealed record ReplayAutoTuneResult(double OffsetHz, string Basis, double? PeakOverFloorDb);

/// <summary>Prefer trusted center metadata. Otherwise find an occupied-band candidate
/// across the selected recording, not just the opening preview. This does not identify
/// a protocol or prove that the strongest signal is the intended satellite.</summary>
public static class ReplayAutoTune
{
    internal readonly record struct FskSearch(double Deviation, double MinimumCenter, double MaximumCenter, double Floor, double Threshold);
    public static ReplayAutoTuneResult Estimate(IReplayIqSource reader, ReplayAutoTuneOptions options,
        CancellationToken token = default, ICollection<ReplayAutoTuneResult>? alternatives = null, Action<int, int>? progress = null)
    {
        int rate = reader.Format.SampleRate;
        double sign = options.Conjugate ? -1 : 1;
        double limit = Math.Max(0, rate / 2.0 - options.OccupiedHz / 2 - rate / 1024.0);
        ReplayAutoTuneResult? nominalResult = null;
        var centers = reader.Metadata.Captures?.Select(c => c.CenterHz).Distinct().ToArray();
        if (centers is { Length: 1 } && centers[0] is double center && options.CarrierHz > 0)
        {
            double nominal = sign * (options.CarrierHz - center);
            if (Math.Abs(nominal) <= limit)
            {
                nominalResult = new(nominal, "recorded-center", null);
                if (alternatives is null) return nominalResult;
            }
        }
        int fft = 4096;
        var peak = new float[fft];
        Array.Fill(peak, -180);
        long length = options.End - options.First;
        if (length <= 0) throw new ArgumentException("Empty automatic tuning interval.");
        // Up to 32 evenly distributed ~0.25 s windows, bounded even for multi-GB recordings.
        long window = Math.Min(length, Math.Max(fft, rate / 4));
        int count = (int)Math.Min(32, Math.Max(1, length / window));
        for (int i = 0; i < count; i++)
        {
            long first = options.First + (long)((Int128)(length - window) * i / Math.Max(1, count - 1));
            ReplaySpectrum.Scan(reader, new(first, first + window, fft, 1), row =>
            {
                for (int k = 0; k < fft; k++) peak[k] = Math.Max(peak[k], row.Dbfs[k]);
            }, token);
            progress?.Invoke(i + 1, count);
        }
        var spectral = Select(peak, rate, limit, options);
        if (alternatives is not null)
        {
            var candidate = spectral;
            for (int i = 0; i < 3 && candidate.Basis != "no-confident-candidate"; i++)
            {
                alternatives.Add(candidate);
                double raw = candidate.OffsetHz * sign;
                for (int k = 0; k < peak.Length; k++)
                    if (Math.Abs((k - peak.Length / 2) * rate / (double)peak.Length - raw) <= options.OccupiedHz)
                        peak[k] = -180;
                candidate = Select(peak, rate, limit, options);
            }
        }
        return nominalResult ?? spectral;
    }

    // Require two local maxima at the expected tone spacing; score by the weaker tone.
    internal static double? TryFskPair(float[] bins, int rate, FskSearch search)
    {
        var (deviation, minimumCenter, maximumCenter, floor, threshold) = search;
        double bin = rate / (double)bins.Length;
        if (deviation <= 2 * bin || deviation >= rate / 4.0) return null;
        int distance = (int)Math.Round(2 * deviation / bin);
        int tolerance = Math.Max(2, (int)Math.Ceiling(distance * .04));
        double? result = null;
        double best = floor + threshold;
        for (int i = 1; i + distance - tolerance < bins.Length - 1; i++)
        {
            if (!IsPeak(bins, i, best)) continue;
            for (int j = Math.Max(i + 1, i + distance - tolerance); j <= i + distance + tolerance && j < bins.Length - 1; j++)
            {
                if (!IsPeak(bins, j, best) || Math.Abs(bins[j] - bins[i]) > 12) continue;
                double center = ((i + j) / 2.0 - bins.Length / 2.0) * bin;
                if (center < minimumCenter || center > maximumCenter) continue;
                best = Math.Min(bins[i], bins[j]);
                result = center;
            }
        }
        return result;
    }

    private static bool IsPeak(float[] bins, int index, double minimum) =>
        Math.Abs(index - bins.Length / 2) > 1 && bins[index] >= minimum &&
        bins[index] >= bins[index - 1] && bins[index] >= bins[index + 1];

    private static ReplayAutoTuneResult Select(float[] peak, int rate, double limit, ReplayAutoTuneOptions options)
    {
        var sorted = (float[])peak.Clone();
        Array.Sort(sorted);
        double floor = sorted[sorted.Length / 2], noise = Math.Pow(10, floor / 10);
        if (TryFskPair(peak, rate, new(options.FskDeviationHz, -limit, limit, floor, 12)) is double pair)
            return new(options.Conjugate ? -pair : pair, "fsk-tone-pair", null);
        double bin = rate / (double)peak.Length;
        int half = (int)Math.Clamp(Math.Ceiling(options.OccupiedHz / (2 * bin)), 2, peak.Length / 4);
        var prefix = new double[peak.Length + 1];
        var weighted = new double[peak.Length + 1];
        for (int k = 0; k < peak.Length; k++)
        {
            // Suppress a single center-bin DC spur in blind acquisition.
            double power = Math.Abs(k - peak.Length / 2) <= 1 ? 0 : Math.Max(0, Math.Pow(10, peak[k] / 10.0) - 2 * noise);
            prefix[k + 1] = prefix[k] + power;
            weighted[k + 1] = weighted[k] + power * (k - peak.Length / 2) * bin;
        }
        int best = -1;
        double score = 0;
        for (int k = half; k < peak.Length - half; k++)
        {
            if (Math.Abs((k - peak.Length / 2) * bin) > limit) continue;
            double energy = prefix[k + half + 1] - prefix[k - half];
            if (energy > score) { best = k; score = energy; }
        }
        if (best < 0 || score <= 0)
            return new(options.FallbackHz, "no-confident-candidate", null);
        double db = 10 * Math.Log10(score / Math.Max(1e-18, noise * (2 * half + 1)));
        if (db < 8 || floor <= -179 && peak.Max() <= -179)
            return new(options.FallbackHz, "no-confident-candidate", db);
        double hz = (weighted[best + half + 1] - weighted[best - half]) / score;
        return new(Math.Clamp(options.Conjugate ? -hz : hz, -limit, limit), "spectral-candidate", db);
    }
}
