namespace SkyRoof.Remote.Foundation.Signals;

public interface IReplayIqSource : IDisposable
{
    ReplayIqFormat Format { get; }
    ReplayRecordingMetadata Metadata { get; }
    long SampleCount { get; }
    long Position { get; }
    void Seek(long sample);
    int Read(Span<float> destination);
}

/// <summary>One continuous sample timeline across independently stored files.
/// Callers must split a discontinuity or a rate/center change into a new attempt.</summary>
public sealed class ReplaySegmentedSource : IReplayIqSource
{
    private readonly IReplayIqSource[] _sources;
    private readonly long[] _starts;
    private int _segment;
    public ReplayIqFormat Format { get; }
    public ReplayRecordingMetadata Metadata { get; }
    public long SampleCount { get; }
    public long Position { get; private set; }

    public ReplaySegmentedSource(IReadOnlyList<IReplayIqSource> sources, ReplayRecordingMetadata metadata)
    {
        if (sources.Count == 0) throw new ArgumentException("No recording segments.");
        _sources = sources.ToArray();
        _starts = new long[sources.Count];
        int rate = sources[0].Format.SampleRate;
        long samples = 0;
        int i = 0;
        foreach (var source in sources)
        {
            if (source.Format.SampleRate != rate || source.SampleCount <= 0)
                throw new ArgumentException("A continuous recording chain requires equal sample rates and nonempty segments.");
            _starts[i++] = samples;
            samples = checked(samples + source.SampleCount);
        }
        SampleCount = samples;
        Format = new(rate, ReplayIqEncoding.Cf32);
        Metadata = metadata;
        Seek(0);
    }

    public void Seek(long sample)
    {
        if (sample < 0 || sample > SampleCount) throw new ArgumentOutOfRangeException(nameof(sample));
        Position = sample;
        int index = Array.BinarySearch(_starts, sample);
        _segment = index >= 0 ? index : ~index - 1;
        _sources[_segment].Seek(sample - _starts[_segment]);
    }

    public int Read(Span<float> destination)
    {
        if ((destination.Length & 1) != 0) throw new ArgumentException("Expected IQ pairs.");
        int total = 0;
        while (Position < SampleCount && !destination.IsEmpty)
        {
            var source = _sources[_segment];
            if (source.Position == source.SampleCount)
            {
                _sources[++_segment].Seek(0);
                continue;
            }
            int read = source.Read(destination);
            if (read <= 0) throw new EndOfStreamException("Segment ended before its declared sample count.");
            total += read;
            Position += read;
            destination = destination[(read * 2)..];
        }
        return total;
    }

    public void Dispose()
    {
        foreach (var source in _sources) source.Dispose();
    }
}
