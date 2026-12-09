using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal static class ReplayBatchCoordinator
{
    internal static async Task<ReplayBatchReply> StartPreparedAsync(ReplayBatchRequest request,
        Func<ReplayStart, DspReplayStart> prepare,
        Func<DspReplayGroupStart, CancellationToken, Task<ReplayBatchReply>> start, CancellationToken token)
    {
        if (request.Attempts.Count == 0) throw new ArgumentException("Batch is empty.");
        string session = request.SessionId.Length == 0 ? Guid.NewGuid().ToString("N") :
            ReplayRecordingStore.Id(request.SessionId);
        var result = new ReplayBatchReply { SessionId = session };
        var group = new DspReplayGroupStart();
        var mapping = new List<int>();
        for (int i = 0; i < request.Attempts.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = new ReplayBatchEntry { Index = i };
            var attempt = request.Attempts[i].Clone();
            attempt.SessionId = session;
            try { group.Attempts.Add(prepare(attempt)); mapping.Add(i); }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is RpcException or IOException or ArgumentException or InvalidOperationException)
            { entry.Error = error.Message; }
            result.Entries.Add(entry);
        }
        if (group.Attempts.Count == 0) return result;
        var started = await start(group, token);
        foreach (var entry in started.Entries)
        {
            var target = result.Entries[mapping[entry.Index]];
            target.Job = entry.Job;
            target.Error = entry.Error;
        }
        return result;
    }
}

internal static class ReplayComparisonReader
{
    internal static ReplayComparison Read(ReplayRecordingStore store, ReplayJob job, CancellationToken token)
    {
        var request = store.Request(job.AttemptId);
        var result = new ReplayComparison
        {
            Job = job, OffsetHz = job.HasAppliedOffsetHz ? job.AppliedOffsetHz : request.OffsetHz, Speed = request.Speed,
            Modulation = request.Profile.Modulation, Framing = request.Profile.Framing, Baud = request.Profile.Baud,
            TrajectoryKnots = request.FrequencyTrack.Count, Conjugate = request.Conjugate
        };
        if (request.HasBandwidthHz) result.BandwidthHz = request.BandwidthHz;
        double sum = 0;
        long snrCount = 0;
        foreach (string line in Lines(store, job.AttemptId, "frames", token))
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            result.FrameCount++;
            var crc = root.TryGetProperty("crcValid", out var value) ? value.ValueKind : JsonValueKind.Null;
            switch (crc)
            {
                case JsonValueKind.True:
                    result.VerifiedCount++;
                    if (root.TryGetProperty("snrDb", out var snr) && snr.ValueKind == JsonValueKind.Number &&
                        snr.TryGetDouble(out double db) && double.IsFinite(db)) { sum += db; snrCount++; }
                    break;
                case JsonValueKind.False: result.FailedCrcCount++; break;
                default: result.UnverifiedCount++; break;
            }
        }
        if (snrCount > 0) result.MeanVerifiedSnrDb = sum / snrCount;
        foreach (string _ in Lines(store, job.AttemptId, "products", token)) result.ProductCount++;
        return result;
    }

    private static IEnumerable<string> Lines(ReplayRecordingStore store, string id, string kind, CancellationToken token)
    {
        // Snapshot the visible byte extent before scanning. Active attempts may continue writing.
        string path = Path.Combine(store.ArchivePath(id), kind + ".jsonl");
        if (!File.Exists(path)) yield break;
        long end = new FileInfo(path).Length, cursor = 0;
        while (cursor < end)
        {
            token.ThrowIfCancellationRequested();
            var page = store.Results(new ReplayPageRequest { AttemptId = id, Stream = kind, Cursor = cursor });
            if (page.NextCursor <= cursor) yield break;
            foreach (string line in page.Lines) yield return line;
            cursor = page.NextCursor;
        }
    }
}
