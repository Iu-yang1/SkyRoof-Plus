using System.Globalization;
using System.Text.Json;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal static partial class WavelogFields
{
    private static readonly string[] Basic = ["call", "band", "mode", "qso_date", "freq", "freq_rx",
        "rst_sent", "rst_rcvd", "gridsquare", "name", "comment", "prop_mode", "sat_name", "state"];
    private static readonly string[] Qsl = ["qsl_sent", "qsl_rcvd", "qsl_sent_via", "qsl_rcvd_via", "qslsdate", "qslrdate"];

    internal static Dictionary<string,string> Remote(JsonElement row)
    {
        var result = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (string key in Basic.Concat(Qsl))
        {
            if (!row.TryGetProperty(key, out var value)) continue;
            string field = Text(value);
            if (key is "freq" or "freq_rx") field = field.Length == 0 ? "0" : field;
            if (key == "mode" && row.TryGetProperty("submode", out var submode) && Text(submode).Length > 0)
                field = Text(submode);
            if (key is "call" or "mode" or "gridsquare" or "prop_mode" or "sat_name" or "state") field = field.ToUpperInvariant();
            if (key == "band") field = field.ToLowerInvariant();
            result[key] = field;
        }
        return result;
    }

    private static string Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Number => value.GetRawText(),
        _ => throw new InvalidDataException("Unexpected Wavelog scalar field.")
    };

    internal static bool SameContact(QsoRecord local, JsonElement remote, int profile)
    {
        if (!remote.TryGetProperty("station_id", out var station) || station.GetInt32() != profile) return false;
        var fields = Remote(remote);
        var own = Local(local);
        return new[] { "call", "band", "mode", "qso_date" }.All(key =>
            fields.TryGetValue(key, out string? value) && value == own[key]) &&
            (fields.GetValueOrDefault("sat_name") ?? "") == local.Satellite;
    }

    internal static Dictionary<string,string> Local(QsoRecord record)
    {
        var fields = new Dictionary<string,string>(StringComparer.Ordinal)
        {
            ["call"] = record.Call, ["band"] = record.Band,
            ["mode"] = record.Submode.Length == 0 ? record.Mode : record.Submode,
            ["qso_date"] = DateTimeOffset.FromUnixTimeMilliseconds(record.UtcMilliseconds).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["freq"] = record.TxHz.ToString(CultureInfo.InvariantCulture), ["freq_rx"] = record.RxHz.ToString(CultureInfo.InvariantCulture),
            ["rst_sent"] = record.Sent, ["rst_rcvd"] = record.Received, ["gridsquare"] = record.Grid,
            ["name"] = record.Name, ["comment"] = record.Notes, ["prop_mode"] = record.Propagation,
            ["sat_name"] = record.Satellite, ["state"] = record.State
        };
        foreach (string key in Qsl)
        {
            string name = key.ToUpperInvariant();
            string field = record.ExtraAdifFields.TryGetValue(name, out string? value) ? value : "";
            if ((key is "qslsdate" or "qslrdate") && DateTime.TryParseExact(field, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                field = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            fields[key] = field;
        }
        return fields;
    }

    internal static Dictionary<string,object?> PatchBody(Dictionary<string,string> fields)
    {
        var result = new Dictionary<string,object?>();
        foreach (var field in fields)
        {
            if (field.Key == "qso_date")
            {
                result["qso_date"] = field.Value[..10];
                result["time_on"] = field.Value[11..];
            }
            else if (field.Key is "freq" or "freq_rx")
                result[field.Key] = long.Parse(field.Value, CultureInfo.InvariantCulture);
            else result[field.Key] = field.Value;
        }
        return result;
    }
}
