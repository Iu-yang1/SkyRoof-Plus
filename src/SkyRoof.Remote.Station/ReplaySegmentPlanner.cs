using System.Text.Json;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.Replay;

namespace SkyRoof.Remote.Station;

/// <summary>Partition a pass into phase-continuous file chains. Unknown or
/// explicitly discontinuous boundaries, rate changes and retunes reset decoder
/// state in a new attempt under the same session. Never insert fictitious IQ.</summary>
internal static class ReplaySegmentPlanner
{
    internal static ReplayBatchRequest Plan(ReplayRecordingStore store, ReplayStart template)
    {
        if (template.Input is null || template.Input.Segments.Count == 0 || template.Profile is null)
            throw new ArgumentException("A segment manifest and profile are required.");
        if (template.FirstSample != 0 || template.HasEndSample || template.FrequencyTrack.Count > 0 ||
            template.HistoricalDoppler?.CenterTrack.Count > 0)
            throw new ArgumentException("Segment sessions use whole files; tune or select ranges in the individual attempts.");
        var batch = new ReplayBatchRequest { SessionId = template.SessionId };
        ReplayStart? group = null;
        int rate = 0;
        long groupSamples = 0;
        DateTimeOffset? groupStart = null;
        double? groupCenter = null;
        foreach (var item in template.Input.Segments)
        {
            if (item.Input is null || item.Input.Segments.Count > 0) throw new ArgumentException("Nested segment input.");
            var info = store.Inspect(item.Input);
            var metadata = JsonSerializer.Deserialize<ReplayRecordingMetadata>(info.MetadataJson,
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var utc = ReplaySourceFactory.Utc(item.StartUtc) ?? metadata?.StartUtc;
            double? center = item.HasCenterHz ? item.CenterHz : metadata?.Captures?.FirstOrDefault()?.CenterHz;
            bool sameTime = !groupStart.HasValue || !utc.HasValue ||
                Math.Abs((utc.Value - groupStart.Value).TotalSeconds - groupSamples / (double)rate) <= .001 + 1.0 / rate;
            bool append = group is not null && item.ContinuousWithPrevious && info.SampleRate == rate &&
                !item.HasOffsetHz && sameTime && (!groupCenter.HasValue || !center.HasValue || groupCenter == center);
            if (!append)
            {
                group = template.Clone();
                group.Input = new ReplayInput { Format = "segments" };
                group.RecordingStartUtc = utc?.ToString("O") ?? (batch.Attempts.Count == 0 ? template.RecordingStartUtc : "");
                if (item.HasOffsetHz) { group.OffsetHz = item.OffsetHz; group.AutoTune = false; }
                if (group.HistoricalDoppler is { } historical && center.HasValue) historical.CenterHz = center.Value;
                batch.Attempts.Add(group);
                groupSamples = 0;
                rate = info.SampleRate;
                groupStart = utc ?? ReplaySourceFactory.Utc(group.RecordingStartUtc);
                groupCenter = center;
            }
            var segment = item.Clone();
            segment.Input = info.Input;
            segment.ContinuousWithPrevious = append;
            if (utc.HasValue) segment.StartUtc = utc.Value.ToString("O");
            if (center.HasValue) segment.CenterHz = center.Value;
            if (group is null) throw new InvalidOperationException("Segment group missing.");
            group.Input.Segments.Add(segment);
            groupSamples = checked(groupSamples + info.SampleCount);
            groupCenter ??= center;
        }
        return batch;
    }
}
