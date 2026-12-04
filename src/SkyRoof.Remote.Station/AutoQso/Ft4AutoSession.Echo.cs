using System.Globalization;
using System.Text.Json;

namespace SkyRoof.Remote.Station;

internal sealed partial class Ft4AutoSession
{
    private static string Normalize(string value) =>
        string.Join(" ", value.Replace("<", "").Replace(">", "").ToUpperInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private async Task AcceptOwnEchoAsync(StationFt4EchoReference reference, JsonElement messages)
    {
        string expected = Normalize(reference.Message);
        var frequencies = new List<double>();
        foreach (var entry in messages.EnumerateArray())
        {
            string raw = entry.GetString() ?? "";
            if (raw.Length < 25 || (raw.Length > 42 && raw[42] == '?') ||
                Normalize(raw.Substring(24, Math.Min(35, raw.Length - 24))) != expected ||
                !double.TryParse(raw.AsSpan(16, 4), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double frequency) || !double.IsFinite(frequency))
                continue;
            frequencies.Add(frequency);
        }
        if (frequencies.Count == 0 || frequencies.Max() - frequencies.Min() > 5) return;
        await Radio.ApplyFt4EchoAsync(reference, frequencies.Average(), Stop);
    }
}
