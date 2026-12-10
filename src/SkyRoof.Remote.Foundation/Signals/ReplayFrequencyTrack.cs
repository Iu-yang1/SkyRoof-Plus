namespace SkyRoof.Remote.Foundation.Signals;

public sealed record ReplayFrequencyPoint(long SampleIndex, double OffsetHz);

/// <summary>Immutable recording-relative frequency correction. Offsets describe the
/// received signal relative to recording center, not transmitter frequency.
/// Do not apply an already corrected trajectory a second time.</summary>
public sealed class ReplayFrequencyTrack
{
    private readonly ReplayFrequencyPoint[] _points;
    public double MaximumAbsoluteOffsetHz { get; }

    public ReplayFrequencyTrack(IEnumerable<ReplayFrequencyPoint> points)
    {
        _points = points.ToArray();
        if (_points.Length == 0) throw new ArgumentException("Frequency track is empty.");
        long previous = -1;
        foreach (var point in _points)
        {
            if (point.SampleIndex <= previous || !double.IsFinite(point.OffsetHz))
                throw new ArgumentException("Track requires finite offsets and strictly increasing nonnegative samples.");
            previous = point.SampleIndex;
        }
        MaximumAbsoluteOffsetHz = _points.Max(p => Math.Abs(p.OffsetHz));
    }

    public double At(long sample)
    {
        if (sample <= _points[0].SampleIndex) return _points[0].OffsetHz;
        if (sample >= _points[^1].SampleIndex) return _points[^1].OffsetHz;
        int lo = 0, hi = _points.Length - 1;
        while (hi - lo > 1)
        {
            int mid = lo + (hi - lo) / 2;
            if (_points[mid].SampleIndex <= sample) lo = mid;
            else hi = mid;
        }
        var a = _points[lo];
        var b = _points[hi];
        return a.OffsetHz + (b.OffsetHz - a.OffsetHz) *
            ((sample - a.SampleIndex) / (double)(b.SampleIndex - a.SampleIndex));
    }
}

/// <summary>Phase-continuous correction across arbitrary input blocks. Each worker
/// owns its oscillator; initializing at a new seek origin starts a new attempt.</summary>
public sealed class ReplayFrequencyMixer
{
    private readonly ReplayFrequencyTrack _track;
    private readonly double _scale, _manualOffset;
    private double _phase;
    public long Position { get; private set; }

    public ReplayFrequencyMixer(ReplayFrequencyTrack track, int sampleRate, long origin, double manualOffset = 0)
    {
        if (sampleRate <= 0 || origin < 0 || !double.IsFinite(manualOffset))
            throw new ArgumentException("Invalid replay mixer geometry.");
        _track = track;
        _scale = -2 * Math.PI / sampleRate;
        _manualOffset = manualOffset;
        Position = origin;
    }

    public void Process(Span<float> iq)
    {
        if ((iq.Length & 1) != 0) throw new ArgumentException("Expected IQ pairs.");
        while (!iq.IsEmpty)
        {
            var (sin, cos) = Math.SinCos(_phase);
            float i = iq[0], q = iq[1];
            iq[0] = (float)(i * cos - q * sin);
            iq[1] = (float)(i * sin + q * cos);
            // Integrate the linear frequency track over the sample interval.
            double hz = (_track.At(Position) + _track.At(Position + 1)) / 2 + _manualOffset;
            _phase = Math.IEEERemainder(_phase + hz * _scale, 2 * Math.PI);
            Position++;
            iq = iq[2..];
        }
    }
}
