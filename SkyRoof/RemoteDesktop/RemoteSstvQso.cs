using System.Globalization;
using System.Text;
using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;
using VE3NEA;

namespace SkyRoof.RemoteDesktop;

internal static class RemoteSstvQso
{
    private static readonly (double Min, double Max, string Name)[] Bands =
    [
        (1.8, 2, "160m"), (3.5, 4, "80m"), (5.06, 5.45, "60m"), (7, 7.3, "40m"),
        (10.1, 10.15, "30m"), (14, 14.35, "20m"), (18.068, 18.168, "17m"),
        (21, 21.45, "15m"), (24.89, 24.99, "12m"), (28, 29.7, "10m"),
        (50, 54, "6m"), (70, 71, "4m"), (144, 148, "2m"), (222, 225, "1.25m"),
        (420, 450, "70cm"), (902, 928, "33cm"), (1240, 1300, "23cm"),
        (2300, 2450, "13cm"), (3300, 3500, "9cm"), (5650, 5925, "6cm"), (10000, 10500, "3cm")
    ];

    internal static string BandFor(long hz) =>
        Bands.FirstOrDefault(b => hz >= b.Min * 1e6 && hz <= b.Max * 1e6).Name ?? "";

    internal static SstvQsoRecord ToImageRecord(QsoRecord q) =>
        new(DateTimeOffset.FromUnixTimeMilliseconds(q.UtcMilliseconds).UtcDateTime, q.Call, q.StationCall,
            Extra(q, "APP_SKYROOF_SSTV_MODE", q.Mode), q.Satellite, q.TxHz, q.RxHz,
            Extra(q, "APP_SKYROOF_SSTV_PICTURE"), q.Notes)
        { RstSent = q.Sent, RstReceived = q.Received, ContactName = q.Name, ContactQth = Extra(q, "QTH") };

    private static string Extra(QsoRecord q, string key, string fallback = "") =>
        q.ExtraAdifFields.TryGetValue(key, out var value) ? value : fallback;

    internal static string ExportAdif(IEnumerable<QsoRecord> rows)
    {
        var result = new StringBuilder("SkyRoof Station SSTV\n<PROGRAMID:7>SkyRoof<EOH>\n");
        foreach (var q in rows.OrderBy(q => q.UtcMilliseconds))
        {
            var utc = DateTimeOffset.FromUnixTimeMilliseconds(q.UtcMilliseconds);
            var entry = new AdifEntry
            {
                ["QSO_DATE"] = utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                ["TIME_ON"] = utc.ToString("HHmmss", CultureInfo.InvariantCulture),
                ["CALL"] = q.Call, ["STATION_CALLSIGN"] = q.StationCall,
                ["BAND"] = q.Band, ["MODE"] = q.Mode, ["MY_GRIDSQUARE"] = q.MyGrid,
                ["GRIDSQUARE"] = q.Grid, ["PROP_MODE"] = q.Propagation, ["SAT_NAME"] = q.Satellite,
                ["RST_SENT"] = q.Sent, ["RST_RCVD"] = q.Received, ["NAME"] = q.Name,
                ["COMMENT"] = q.Notes, ["APP_SKYROOF_QSO_ID"] = q.Id,
                ["APP_SKYROOF_UTC_MS"] = q.UtcMilliseconds.ToString(CultureInfo.InvariantCulture)
            };
            if (q.TxHz > 0) entry["FREQ"] = (q.TxHz / 1000000m).ToString("0.######", CultureInfo.InvariantCulture);
            if (q.RxHz > 0) entry["FREQ_RX"] = (q.RxHz / 1000000m).ToString("0.######", CultureInfo.InvariantCulture);
            foreach (string empty in entry.Where(kv => kv.Value.Length == 0).Select(kv => kv.Key).ToArray())
                entry.Remove(empty);
            string core = AdifFile.QsoToString(entry);
            result.Append(core[..^6]).Append(AdifExtensionFields.Format(q)).Append("<EOR>\n");
        }
        return result.ToString();
    }
}
