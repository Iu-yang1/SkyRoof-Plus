using System.Globalization;
using System.Text.Json;
using SkyRoof.Orbit.Contracts;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

/// <summary>Generate a frozen receive-frequency trajectory at recording UTC.
/// The supplied historical elements and ground site are authoritative.</summary>
internal static class ReplayHistoricalTrack
{
    private const double C = 299792458.0;

    internal static void Resolve(ReplayStart request, ReplayRecordingInfo info, IOrbitBackend? backend)
    {
        var h = request.HistoricalDoppler;
        if (h is null) return;
        if (request.FrequencyTrack.Count != 0)
            throw new ArgumentException("Select either historical orbit prediction or an explicit frequency track.");
        if (!double.IsFinite(h.CarrierHz) || h.CarrierHz <= 0 ||
            !double.IsFinite(h.LatitudeDegrees) || h.LatitudeDegrees is < -90 or > 90 ||
            !double.IsFinite(h.LongitudeDegrees) || h.LongitudeDegrees is < -180 or > 180 ||
            !double.IsFinite(h.HeightMetres))
            throw new ArgumentException("Invalid historical carrier or ground site.");

        var center = Center(h);
        var utc = RecordingUtc(request, info);
        IOrbitTrack? orbit = h.AlreadyDopplerCorrected ? null :
            (backend ?? throw new InvalidOperationException("Historical orbit backend unavailable."))
                .CreateTleTrack(h.TleLine1, h.TleLine2);
        if (orbit is not null && orbit.NoradNumber != request.Profile.NoradId)
            throw new ArgumentException("Historical TLE NORAD differs from replay satellite.");
        var site = new GroundStationSpec(h.LatitudeDegrees, h.LongitudeDegrees, h.HeightMetres);
        long first = request.FirstSample;
        double preroll = request.HasPreRollSeconds ? request.PreRollSeconds : 2;
        if (!double.IsFinite(preroll) || preroll < 0) throw new ArgumentException("Invalid pre-roll.");
        first -= (long)Math.Min(first, preroll * info.SampleRate);
        long end = request.HasEndSample ? request.EndSample : info.SampleCount;
        long step = Step(h.StepSeconds, info.SampleRate, end - first);
        var samples = new SortedSet<long> { first, end };
        for (long at = first; end - at > step;)
        {
            at += step;
            samples.Add(at);
        }
        foreach (var p in h.CenterTrack)
            if (p.SampleIndex > first && p.SampleIndex < end) samples.Add(p.SampleIndex);

        foreach (long sample in samples)
        {
            double velocity = orbit?.Observe(site, utc.AddSeconds(sample / (double)info.SampleRate)).RangeRateMetresPerSecond ?? 0;
            double hz = h.CarrierHz * (1 - velocity / C) - center.At(sample);
            if (!double.IsFinite(hz)) throw new InvalidDataException("Historical orbit returned nonfinite Doppler.");
            request.FrequencyTrack.Add(new ReplayFrequencyKnot { SampleIndex = sample, OffsetHz = hz });
        }
        request.RecordingStartUtc = utc.ToString("O");
    }

    private static ReplayFrequencyTrack Center(ReplayHistoricalDoppler h)
    {
        if (h.CenterTrack.Count > 0)
        {
            if (h.CenterTrack.Any(p => p.CenterHz <= 0))
                throw new ArgumentException("Recording center must be positive.");
            return new ReplayFrequencyTrack(h.CenterTrack.Select(p => new ReplayFrequencyPoint(p.SampleIndex, p.CenterHz)));
        }
        if (!double.IsFinite(h.CenterHz) || h.CenterHz <= 0)
            throw new ArgumentException("Historical recording center is required.");
        return new ReplayFrequencyTrack([new(0, h.CenterHz)]);
    }

    private static DateTimeOffset RecordingUtc(ReplayStart request, ReplayRecordingInfo info)
    {
        if (request.RecordingStartUtc.Length > 0)
        {
            string value = request.RecordingStartUtc;
            int t = value.IndexOf('T');
            if (t >= 0 && (value.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                value.IndexOf('+', t) >= 0 || value.IndexOf('-', t) >= 0) &&
                DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var utc))
                return utc.ToUniversalTime();
            throw new ArgumentException("Recording start UTC requires an explicit timezone.");
        }
        var metadata = JsonSerializer.Deserialize<ReplayRecordingMetadata>(info.MetadataJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return metadata?.StartUtc ?? throw new ArgumentException("Historical correction requires trusted recording UTC.");
    }

    private static long Step(double seconds, int rate, long span)
    {
        if (seconds == 0) seconds = 1;
        if (!double.IsFinite(seconds) || seconds <= 0) throw new ArgumentException("Invalid trajectory step.");
        // Keep generated trajectories within the RPC/manifest budget; long recordings can
        // explicitly select a larger step. Do not silently coarsen scientific results.
        double value = Math.Max(1, seconds * rate);
        if (value > long.MaxValue || span / value > 100000)
            throw new ArgumentException("Select a larger trajectory step for this duration.");
        return (long)Math.Round(value);
    }
}
