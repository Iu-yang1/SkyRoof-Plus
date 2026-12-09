using System.Text.Json;
using Google.Protobuf;
using SkyRoof.Remote.Ipc;
using SkyRoof.Telemetry;

namespace SkyRoof.Remote.Station;

/// <summary>Derived recovery only: input archives remain unchanged. Independent
/// capture identities and CRC evidence are retained, including conflicts.</summary>
internal static class ReplayAricaRecovery
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static ReplayJob Recover(ReplayRecordingStore store, ReplayAricaRecoveryRequest request, CancellationToken token)
    {
        var ids = request.AttemptIds.Select(ReplayRecordingStore.Id).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) throw new ArgumentException("Select ARICA-2 source attempts.");
        var capture = new Arica2CrossCapture();
        var sources = new List<ReplayJob>();
        foreach (string id in ids)
        {
            token.ThrowIfCancellationRequested();
            var source = store.Status(id);
            var original = store.Request(id);
            if (original.Profile.NoradId != 68796 || source.State != "Completed")
                throw new ArgumentException("Recovery requires completed ARICA-2 decode attempts.");
            sources.Add(source);
            Collect(store.ArchivePath(id), id, capture, token);
        }
        return Save(store, capture, sources, token);
    }

    private static void Collect(string directory, string id, Arica2CrossCapture capture, CancellationToken token)
    {
        foreach (string line in File.ReadLines(Path.Combine(directory, "frames.jsonl")))
        {
            token.ThrowIfCancellationRequested();
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.GetProperty("crcValid").ValueKind != JsonValueKind.True ||
                root.GetProperty("innerTransport").GetBoolean()) continue;
            if (root.GetProperty("hex").GetString() is { } hex)
                capture.Accept(id, Convert.FromHexString(hex));
        }
    }

    private static ReplayJob Save(ReplayRecordingStore store, Arica2CrossCapture capture,
        List<ReplayJob> sources, CancellationToken token)
    {
        string id = Guid.NewGuid().ToString("N");
        string now = DateTimeOffset.UtcNow.ToString("O");
        var source = sources[0];
        var job = new ReplayJob
        {
            AttemptId = id, SessionId = source.SessionId, RecordingId = source.RecordingId,
            State = "Completed", Satellite = "ARICA-2 joint recovery", StartedUtc = now, UpdatedUtc = now,
            SampleRate = source.SampleRate, Detail = "Derived from " + sources.Count + " completed archives"
        };
        string directory = Path.Combine(store.Root, "OfflineReplay", job.SessionId, job.RecordingId, id);
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "attempt.json"), JsonSerializer.Serialize(new
            {
                kind = "arica2-joint-recovery", sourceKind = "OfflineReplay", attemptId = id,
                sourceAttempts = sources.Select(s => new { s.AttemptId, s.RecordingId, s.SessionId }),
                association = "two distinct high-diversity overlapping RF packets; no contradictory overlap"
            }, Json));
            File.WriteAllText(Path.Combine(directory, "frames.jsonl"), "");
            using (var output = File.CreateText(Path.Combine(directory, "products.jsonl")))
            {
                int index = 0;
                foreach (var image in capture.Recover(token))
                    WriteImage(directory, output, image, ++index);
            }
            File.WriteAllText(Path.Combine(directory, "completed.json"), JsonSerializer.Serialize(new { completedUtc = DateTimeOffset.UtcNow }, Json));
            token.ThrowIfCancellationRequested();
            var original = store.Request(source.AttemptId);
            store.CreateAttempt(job, original);
            return job;
        }
        catch
        {
            Directory.Delete(directory, true);
            throw;
        }
    }

    private static void WriteImage(string directory, TextWriter output, Arica2CrossCaptureImage image, int index)
    {
        string? contiguous = Write(directory, $"arica2-joint-{index}-contiguous.jpg", image.ContiguousJpeg);
        string? partial = Write(directory, $"arica2-joint-{index}-partial.jpg", image.Partial?.Jpeg);
        output.WriteLine(JsonSerializer.Serialize(new
        {
            kind = "arica2-joint-candidate", label = $"ARICA-2 candidate {index}",
            image.Anchor, image.Sources, image.Progress, contiguous, partial,
            received = image.Progress.Received, expected = Arica2Protocol.PacketCount,
            recoveredIntervals = image.Partial?.RecoveredIntervals,
            headerFromTemplate = image.Partial?.HeaderFromTemplate,
            endObserved = image.Partial?.EndObserved,
            validatedJpeg = false
        }, Json));
    }

    private static string? Write(string directory, string name, byte[]? bytes)
    {
        if (bytes is null) return null;
        File.WriteAllBytes(Path.Combine(directory, name), bytes);
        return name;
    }
}
