using System.Text.Json;

namespace SkyRoof.RemoteDesktop;

/// <summary>Merge independent attempts, not repeated transmissions within one attempt.
/// Recording-relative frame times are estimates: match only identical CRC-valid payloads
/// with the same recording, NORAD, framing and transport layer within 250 ms.</summary>
internal sealed class ReplayVerifiedFrameMerge
{
    private sealed record Entry(double? Time, JsonElement Frame, HashSet<string> Attempts);
    private readonly Dictionary<string, List<Entry>> _groups = new(StringComparer.Ordinal);
    internal int Count => _groups.Values.Sum(g => g.Count);

    internal void Add(string attempt, string line)
    {
        using var doc = JsonDocument.Parse(line);
        var f = doc.RootElement;
        if (!f.TryGetProperty("crcValid", out var crc) || crc.ValueKind != JsonValueKind.True) return;
        string Field(string key) => f.TryGetProperty(key, out var v) ? v.ToString() : "";
        double? time = f.TryGetProperty("recordingSeconds", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetDouble(out double seconds) && double.IsFinite(seconds) ? seconds : null;
        string recording = Field("recordingId"), norad = Field("noradId"), hex = Field("hex");
        string key = string.Join("|", recording, norad, Field("framing"), Field("innerTransport"), hex);
        if (!_groups.TryGetValue(key, out var entries)) _groups[key] = entries = [];
        var match = time.HasValue && recording.Length > 0 && norad.Length > 0 && hex.Length > 0
            ? entries.Where(v => v.Time.HasValue && !v.Attempts.Contains(attempt) && Math.Abs(v.Time.Value - time.Value) <= .25)
                .OrderBy(v => Math.Abs(v.Time.GetValueOrDefault() - time.GetValueOrDefault())).FirstOrDefault() : null;
        if (match is not null) match.Attempts.Add(attempt);
        else entries.Add(new(time, f.Clone(), new(StringComparer.Ordinal) { attempt }));
    }

    internal IEnumerable<string> Export() => _groups.Values.SelectMany(g => g)
        .OrderBy(e => e.Frame.GetProperty("recordingId").ToString()).ThenBy(e => e.Time)
        .Select(e => JsonSerializer.Serialize(new { frame = e.Frame, sourceAttempts = e.Attempts.OrderBy(s => s).ToArray() }));
}
