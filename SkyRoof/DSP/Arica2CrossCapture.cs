namespace SkyRoof.Telemetry;

public sealed record Arica2CaptureSource(string AttemptId, int CommandId);
public sealed record Arica2CrossCaptureImage(Arica2CaptureSource Anchor,
    IReadOnlyList<Arica2CaptureSource> Sources, Arica2ImageProgress Progress,
    byte[]? ContiguousJpeg, Arica2PartialImage? Partial);

/// <summary>Preserve attempt identity even for equal command IDs. Association is
/// based on actual overlapping high-diversity RF packets, never on command ID.</summary>
public sealed class Arica2CrossCapture
{
    private readonly Dictionary<Arica2CaptureSource, Arica2ImagePackets> _candidates = new();

    public Arica2PacketResult Accept(string attempt, ReadOnlySpan<byte> frame)
    {
        if (!Arica2Protocol.TryReadImagePacket(frame, out int command, out _))
            return Arica2PacketResult.NotImage;
        var key = new Arica2CaptureSource(attempt, command);
        if (!_candidates.TryGetValue(key, out var packets))
            _candidates.Add(key, packets = new Arica2ImagePackets(command));
        return packets.Add(frame);
    }

    public IEnumerable<Arica2CrossCaptureImage> Recover(CancellationToken token = default)
    {
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var anchor in _candidates.OrderBy(x => x.Key.AttemptId, StringComparer.Ordinal).ThenBy(x => x.Key.CommandId))
        {
            token.ThrowIfCancellationRequested();
            var merged = anchor.Value.CopyAs(anchor.Key.CommandId);
            var sources = new List<Arica2CaptureSource> { anchor.Key };
            foreach (var candidate in _candidates.OrderBy(x => x.Key.AttemptId, StringComparer.Ordinal).ThenBy(x => x.Key.CommandId))
            {
                if (candidate.Key == anchor.Key || !anchor.Value.CanAssociate(candidate.Value) ||
                    !Compatible(merged, candidate.Value)) continue;
                merged.MergeFrom(candidate.Value);
                sources.Add(candidate.Key);
            }
            string key = string.Join("|", sources.OrderBy(s => s.AttemptId, StringComparer.Ordinal)
                .ThenBy(s => s.CommandId).Select(s => $"{s.AttemptId}:{s.CommandId}"));
            if (!emitted.Add(key)) continue;
            yield return new(anchor.Key, sources.AsReadOnly(), merged.GetProgress() with
            {
                Conflicts = anchor.Value.Conflicts, SuggestedGroupIndex = merged.RepairGroup()
            }, merged.ExtractContiguousJpeg(), merged.RecoverPartial());
        }
    }

    private static bool Compatible(Arica2ImagePackets a, Arica2ImagePackets b)
    {
        for (int id = 1; id <= Arica2Protocol.PacketCount; id++)
            if (a.PayloadAt(id) is byte[] first && b.PayloadAt(id) is byte[] second &&
                !first.AsSpan().SequenceEqual(second)) return false;
        return true;
    }
}
