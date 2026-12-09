namespace SkyRoof.Telemetry;

/// <summary>Operator-selected capture session. Command ID is a candidate discriminator,
/// not an image identity. Raw evidence, including conflicting duplicates, is retained.</summary>
public sealed record Arica2AssociatedImage(Arica2ImageProgress Progress, IReadOnlyList<int> SourceCommands,
    byte[]? ContiguousJpeg, Arica2PartialImage? Partial);

public sealed class Arica2CaptureSession
{
    private readonly Dictionary<int, Arica2ImagePackets> candidates = new();
    private readonly List<byte[]> evidence = new();
    private readonly Action<byte[]>? evidenceSink;

    public Arica2CaptureSession() { }

    // An external sink owns durable evidence instead of keeping an unbounded
    // duplicate/conflict history in memory during long offline recordings.
    public Arica2CaptureSession(Action<byte[]> evidenceSink) =>
        this.evidenceSink = evidenceSink ?? throw new ArgumentNullException(nameof(evidenceSink));
    public IReadOnlyList<int> CommandIds => candidates.Keys.Order().ToArray();

    public Arica2PacketResult Accept(ReadOnlySpan<byte> frame)
    {
        if (!Arica2Protocol.TryReadImagePacket(frame, out int command, out _))
            return Arica2PacketResult.NotImage;
        if (!candidates.TryGetValue(command, out var candidate))
            candidates.Add(command, candidate = new Arica2ImagePackets(command));
        var result = candidate.Add(frame);
        if (result is Arica2PacketResult.Added or Arica2PacketResult.Conflict)
        {
            byte[] copy = frame.ToArray();
            if (evidenceSink is null) evidence.Add(copy);
            else evidenceSink(copy);
        }
        return result;
    }

    public Arica2ImageProgress? Progress(int command) =>
        candidates.TryGetValue(command, out var candidate) ? candidate.GetProgress() : null;

    public byte[]? ExtractJpeg(int command) =>
        candidates.TryGetValue(command, out var candidate) ? candidate.ExtractContiguousJpeg() : null;

    public Arica2PartialImage? RecoverPartial(int command) =>
        candidates.TryGetValue(command, out var candidate) ? candidate.RecoverPartial() : null;

    // Original evidence stays immutable. Associated views are derived and can
    // be revoked automatically if a later packet contradicts the association.
    public Arica2AssociatedImage? Associated(int command)
    {
        if (!candidates.TryGetValue(command, out var primary)) return null;
        var merged = primary.CopyAs(command);
        var accepted = new List<Arica2ImagePackets> { primary };
        foreach (var candidate in candidates.Values.OrderBy(c => c.CommandId))
        {
            if (candidate == primary || !primary.CanAssociate(candidate)) continue;
            if (accepted.Any(prior => Enumerable.Range(1, 325).Any(id =>
                prior.PayloadAt(id) is byte[] a && candidate.PayloadAt(id) is byte[] b &&
                !a.AsSpan().SequenceEqual(b)))) continue;
            merged.MergeFrom(candidate);
            accepted.Add(candidate);
        }
        var progress = merged.GetProgress() with
        {
            Conflicts = primary.Conflicts,
            SuggestedGroupIndex = merged.RepairGroup()
        };
        return new Arica2AssociatedImage(progress, accepted.Select(x => x.CommandId).ToArray(),
            merged.ExtractContiguousJpeg(), merged.RecoverPartial());
    }

    // Text format compatible with the official Python decoder: one space-delimited KISS frame per line.
    public void WriteKissLog(TextWriter writer)
    {
        if (evidenceSink is not null) throw new InvalidOperationException("Evidence is owned by the external sink.");
        foreach (var frame in evidence)
            writer.WriteLine(string.Join(" ", Arica2Protocol.EncodeKiss(frame).Select(b => b.ToString("X2"))));
    }

    public static Arica2CaptureSession ReadKissLog(TextReader reader)
    {
        var result = new Arica2CaptureSession();
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            string compact = string.Concat(line.Where(c => !char.IsWhiteSpace(c)));
            if (!compact.StartsWith("C0", StringComparison.OrdinalIgnoreCase) ||
                !compact.EndsWith("C0", StringComparison.OrdinalIgnoreCase) ||
                compact.Length % 2 != 0) continue;
            byte[] encoded;
            try { encoded = Convert.FromHexString(compact); }
            catch (FormatException) { continue; }
            foreach (var data in new KissDataDecoder().Feed(encoded))
                if (data.Port == 0) result.Accept(data.Payload);
        }
        return result;
    }
}


/// <summary>Durable session files, one independent capture per log. Atomic replacement
/// keeps the preceding checkpoint readable if a new checkpoint is interrupted.</summary>
public sealed class Arica2CaptureArchive
{
    private readonly string directory;

    public Arica2CaptureArchive(string directory)
    {
        this.directory = Path.GetFullPath(directory);
    }

    public string NewPath() => Path.Combine(directory,
        $"ARICA-2_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.log");

    public IReadOnlyList<string> List()
    {
        if (!Directory.Exists(directory)) return Array.Empty<string>();
        return Directory.EnumerateFiles(directory, "ARICA-2_*.log")
            .OrderByDescending(File.GetLastWriteTimeUtc).ToArray();
    }

    public Arica2CaptureSession Read(string path)
    {
        using var reader = File.OpenText(path);
        return Arica2CaptureSession.ReadKissLog(reader);
    }

    public void Checkpoint(string path, Arica2CaptureSession session)
    {
        Directory.CreateDirectory(directory);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = File.CreateText(temp))
                session.WriteKissLog(writer);
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
