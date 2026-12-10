namespace SkyRoof.Remote.Dsp;

/// <summary>Retain only the short acquisition trials, not every verified frame in a long replay.
/// Distinct RF times carrying identical payloads remain independent.</summary>
internal sealed class ReplaySupplementalIndex
{
    private sealed class Candidate(ReplayFrame frame, double seconds)
    {
        internal ReplayFrame Frame { get; } = frame;
        internal double Seconds { get; } = seconds;
        internal bool Matched { get; set; }
    }

    private readonly Dictionary<string, List<Candidate>> _candidates = new(StringComparer.Ordinal);

    internal ReplaySupplementalIndex(IEnumerable<ReplayFrame> frames)
    {
        foreach (var frame in frames)
        {
            if (frame.Frame.CrcValid != true || frame.RecordingSeconds is not double at) continue;
            string key = Key(frame);
            if (!_candidates.TryGetValue(key, out var candidates)) _candidates[key] = candidates = [];
            candidates.Add(new(frame, at));
        }
    }

    private static string Key(ReplayFrame frame) =>
        frame.InnerTransport + ":" + frame.Frame.Framing + ":" + Convert.ToHexString(frame.Frame.Bytes);

    internal void Observe(ReplayFrame frame, double at)
    {
        if (_candidates.Count == 0 || !_candidates.TryGetValue(Key(frame), out var candidates)) return;
        foreach (var candidate in candidates)
            if (Math.Abs(candidate.Seconds - at) <= .25) candidate.Matched = true;
    }

    internal void Drain(Action<ReplayFrame> accept)
    {
        foreach (var candidate in _candidates.Values.SelectMany(items => items).OrderBy(item => item.Seconds))
        {
            if (candidate.Matched) continue;
            accept(candidate.Frame);
            Observe(candidate.Frame, candidate.Seconds);
        }
    }
}
