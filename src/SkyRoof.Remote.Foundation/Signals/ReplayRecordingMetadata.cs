using System.Globalization;
using System.Text.Json;

namespace SkyRoof.Remote.Foundation.Signals;

public sealed record ReplayRecordingEvent(DateTimeOffset? Utc, string EventType, string? Satellite,
    int? NoradId, string? Transmitter, string? TransmitterId, string? Mode);

public sealed record ReplayCapture(long SampleStart, double? CenterHz, DateTimeOffset? Utc);

public sealed record ReplayRecordingMetadata(DateTimeOffset? StartUtc, string? TimeSource,
    IReadOnlyList<ReplayRecordingEvent> Events, string? Warning = null,
    IReadOnlyList<ReplayCapture>? Captures = null)
{
    public static ReplayRecordingMetadata Read(string recordingPath, string? metadataJson = null)
    {
        string sidecar = recordingPath + ".json";
        if (string.IsNullOrWhiteSpace(metadataJson) && !File.Exists(sidecar)) return new(null, null, []);
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(metadataJson) ? File.ReadAllText(sidecar) : metadataJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Expected recording object.");
            var start = ReadUtc(root, "StartUtc");
            var events = new List<ReplayRecordingEvent>();
            if (root.TryGetProperty("Events", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in list.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    int? norad = e.TryGetProperty("NoradId", out var n) &&
                        n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out int id) && id > 0 ? id : null;
                    events.Add(new(ReadUtc(e, "Utc"), Text(e, "EventType") ?? "", Text(e, "Satellite"),
                        norad, Text(e, "Transmitter"), Text(e, "TransmitterId"), Text(e, "Mode")));
                }
            }
            // No fallback to first selection, file name, or filesystem modification time:
            // these are not proven to be the first recorded sample.
            return new(start, start.HasValue ? "SkyRoof RecordingEvents.StartUtc" : null,
                events.AsReadOnly(), start.HasValue ? null : "Recording start UTC missing or ambiguous.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(null, null, [], "Recording sidecar could not be read: " + e.Message);
        }
    }

    private static string? Text(JsonElement element, string key) =>
        element.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static DateTimeOffset? ReadUtc(JsonElement element, string key)
    {
        string? s = Text(element, key);
        if (string.IsNullOrWhiteSpace(s)) return null;
        // ISO-8601 timestamps need an explicit zone. Never use the computer's local timezone.
        int t = s.IndexOf('T');
        if (t < 0 || !(s.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
            s.IndexOf('+', t) >= 0 || s.IndexOf('-', t) >= 0)) return null;
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) &&
            result != default ? result.ToUniversalTime() : null;
    }
}
