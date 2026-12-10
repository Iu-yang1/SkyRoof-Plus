using System.Text.Json;

namespace SkyRoof.Remote.Foundation.Signals;

/// <summary>SigMF core, contiguous single-channel complex datasets. Captures retain
/// their original stream indexes; gaps must never be silently treated as continuous IQ.</summary>
internal static class ReplaySigMf
{
    internal static (ReplayIqFormat Format, ReplayRecordingMetadata Metadata) Parse(
        string path, string? supplied, bool swapIq)
    {
        string json = string.IsNullOrWhiteSpace(supplied)
            ? File.ReadAllText(Path.ChangeExtension(path, ".sigmf-meta")) : supplied;
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("global", out var global) ||
            !global.TryGetProperty("core:datatype", out var datatype) ||
            !global.TryGetProperty("core:sample_rate", out var sampleRate) ||
            !sampleRate.TryGetDouble(out double rate) || rate <= 0 || rate > int.MaxValue || rate != Math.Truncate(rate))
            throw new InvalidDataException("SigMF needs a supported complex datatype and integer sample rate.");
        if (Integer(global, "core:num_channels", 1) != 1 ||
            Integer(global, "core:trailing_bytes", 0) != 0)
            throw new InvalidDataException("SigMF requires a single complex channel without trailing bytes.");
        string? type = datatype.GetString();
        var encoding = type switch
        {
            "cf32_le" or "cf32_be" => ReplayIqEncoding.Cf32,
            "ci16_le" or "ci16_be" => ReplayIqEncoding.Cs16,
            "cu8" => ReplayIqEncoding.Cu8,
            _ => throw new InvalidDataException("Unsupported SigMF datatype: " + type)
        };
        var format = new ReplayIqFormat((int)rate, encoding,
            BigEndian: type?.EndsWith("_be", StringComparison.Ordinal) == true, SwapIq: swapIq);
        long offset = Integer(global, "core:offset", 0);
        if (offset < 0) throw new InvalidDataException("Invalid SigMF sample offset.");
        long count = new FileInfo(path).Length / format.BytesPerSample;
        var captures = ReadCaptures(root, offset, count);
        DateTimeOffset? startUtc = captures.FirstOrDefault(c => c.SampleStart == 0)?.Utc;
        string? warning = captures.Count > 1
            ? "Multiple SigMF captures: inspect center changes and original sample indexes before selecting a range."
            : startUtc.HasValue ? null : "SigMF capture start UTC missing.";
        return (format, new(startUtc, startUtc.HasValue ? "SigMF core:datetime" : null,
            [], warning, captures.AsReadOnly()));
    }

    private static List<ReplayCapture> ReadCaptures(JsonElement root, long offset, long count)
    {
        var captures = new List<ReplayCapture>();
        if (!root.TryGetProperty("captures", out var list)) return captures;
        long previous = -1;
        foreach (var item in list.EnumerateArray())
        {
            long absolute = Integer(item, "core:sample_start", -1);
            long sample = checked(absolute - offset);
            long global = Integer(item, "core:global_index", absolute);
            if (sample < 0 || sample >= count || sample <= previous ||
                Integer(item, "core:header_bytes", 0) != 0)
                throw new InvalidDataException("Invalid SigMF capture geometry or non-conforming dataset header.");
            if (global != absolute)
                throw new InvalidDataException("SigMF contains missing samples; use contiguous capture segments until gap-aware replay is available.");
            double? center = item.TryGetProperty("core:frequency", out var f) && f.TryGetDouble(out double hz) &&
                double.IsFinite(hz) ? hz : null;
            captures.Add(new(sample, center, ReplayRecordingMetadata.ReadUtc(item, "core:datetime")));
            previous = sample;
        }
        return captures;
    }

    private static long Integer(JsonElement obj, string key, long fallback) =>
        obj.TryGetProperty(key, out var value)
            ? value.TryGetInt64(out long result) ? result : throw new InvalidDataException("Invalid SigMF " + key)
            : fallback;
}
