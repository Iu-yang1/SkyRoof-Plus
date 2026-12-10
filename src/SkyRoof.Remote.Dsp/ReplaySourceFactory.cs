using System.Globalization;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Replay;

internal static class ReplaySourceFactory
{
    internal static IReplayIqSource Open(ReplayInput input, IReadOnlyList<string> paths)
    {
        if (input.Segments.Count == 0)
            return OpenSingle(input, paths.Single());
        if (paths.Count != input.Segments.Count) throw new ArgumentException("Segment path count mismatch.");
        var sources = new List<IReplayIqSource>();
        try
        {
            for (int i = 0; i < paths.Count; i++)
            {
                var item = input.Segments[i];
                if (item.Input is null || item.Input.Segments.Count != 0 || (i > 0 && !item.ContinuousWithPrevious))
                    throw new ArgumentException("Segment chain must be flat and explicitly continuous.");
                sources.Add(OpenSingle(item.Input, paths[i]));
            }
            return new ReplaySegmentedSource(sources, Metadata(input, sources));
        }
        catch
        {
            foreach (var source in sources) source.Dispose();
            throw;
        }
    }

    private static ReplayIqReader OpenSingle(ReplayInput input, string path) =>
        ReplayIqReader.Open(path, input.Format, input.SampleRate, input.BigEndian, input.SwapIq, input.MetadataJson);

    private static ReplayRecordingMetadata Metadata(ReplayInput input, List<IReplayIqSource> sources)
    {
        long offset = 0;
        var captures = new List<ReplayCapture>();
        var events = new List<ReplayRecordingEvent>();
        var first = input.Segments[0];
        var start = Utc(first.StartUtc) ?? sources[0].Metadata.StartUtc;
        double? previousCenter = null;
        for (int i = 0; i < sources.Count; i++)
        {
            var segment = input.Segments[i];
            var source = sources[i];
            var utc = Utc(segment.StartUtc) ?? source.Metadata.StartUtc;
            double? center = segment.HasCenterHz ? segment.CenterHz : source.Metadata.Captures?.FirstOrDefault()?.CenterHz;
            if (center.HasValue && (!double.IsFinite(center.Value) || center.Value <= 0))
                throw new ArgumentException("Invalid segment recording center.");
            if (i > 0 && (segment.HasOffsetHz || (previousCenter.HasValue && center.HasValue && previousCenter != center)))
                throw new ArgumentException("Center/tuning change requires a new segment attempt.");
            if (start.HasValue && utc.HasValue && Math.Abs((utc.Value - start.Value).TotalSeconds -
                offset / (double)sources[0].Format.SampleRate) > 1.0 / sources[0].Format.SampleRate + .001)
                throw new ArgumentException("Segment timestamps indicate a discontinuity.");
            captures.Add(new(offset, center, utc));
            events.AddRange(source.Metadata.Events);
            offset = checked(offset + source.SampleCount);
            previousCenter = center ?? previousCenter;
        }
        return new(start, start.HasValue ? "Explicit contiguous segment chain" : null,
            events, "Continuity asserted by operator; no samples synthesized.", captures);
    }

    internal static DateTimeOffset? Utc(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        int t = text.IndexOf('T');
        if (t < 0 || !(text.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
            text.IndexOf('+', t) >= 0 || text.IndexOf('-', t) >= 0) ||
            !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var utc))
            throw new ArgumentException("Segment start requires ISO-8601 UTC with timezone.");
        return utc.ToUniversalTime();
    }
}
