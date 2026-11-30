using System.Globalization;
using System.Text.Json;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal static partial class WavelogFields
{
    internal static QsoRecord Apply(QsoRecord source, Dictionary<string,string> updates, JsonElement remote)
    {
        var result = source.Clone();
        foreach (var field in updates)
        {
            string value = field.Value;
            switch (field.Key)
            {
                case "call": result.Call = value; break;
                case "band": result.Band = value; break;
                case "mode":
                    result.Mode = remote.TryGetProperty("mode", out var mode) ? Text(mode).ToUpperInvariant() : value;
                    result.Submode = remote.TryGetProperty("submode", out var submode) ? Text(submode).ToUpperInvariant() : "";
                    if (result.Mode is "FT4" or "Q65") { result.Submode = result.Mode; result.Mode = "MFSK"; }
                    break;
                case "qso_date":
                    result.UtcMilliseconds = DateTimeOffset.ParseExact(value, "yyyy-MM-dd HH:mm:ss",
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).ToUnixTimeMilliseconds();
                    break;
                case "freq": result.TxHz = long.Parse(value, CultureInfo.InvariantCulture); break;
                case "freq_rx": result.RxHz = long.Parse(value, CultureInfo.InvariantCulture); break;
                case "rst_sent": result.Sent = value; break;
                case "rst_rcvd": result.Received = value; break;
                case "gridsquare": result.Grid = value; break;
                case "name": result.Name = value; break;
                case "comment": result.Notes = value; break;
                case "prop_mode": result.Propagation = value; break;
                case "sat_name": result.Satellite = value; break;
                case "state": result.State = value; break;
                default:
                    string key = field.Key.ToUpperInvariant();
                    if (value.Length == 0) { result.ExtraAdifFields.Remove(key); result.ExtraAdifTypes.Remove(key); }
                    else result.ExtraAdifFields[key] = field.Key is "qslsdate" or "qslrdate" ? value.Replace("-", "") : value;
                    break;
            }
        }
        return StationLogbookService.Normalize(result);
    }
}
