using System.Globalization;
using System.Net;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

// QRZ Logbook API: FETCH with AFTERLOGID, INSERT without REPLACE.
// Logbook keys are supplied as form data, never embedded in a URL.
internal sealed class QrzLogbookProtocol(HttpClient http, WavelogSettings settings) : IExternalLogProvider
{
    private const int PageSize = 100;

    public async Task<ExternalLogPage> PullAsync(long cursor, CancellationToken token)
    {
        var response = await RequestAsync("FETCH", new("OPTION",
            FormattableString.Invariant($"AFTERLOGID:{checked(cursor + 1)},MAX:{PageSize},TYPE:ADIF")), token);
        RequireOk(response);
        int count = ParseCount(response);
        string adif = response.GetValueOrDefault("ADIF") ?? "";
        if (count == 0 && adif.Length == 0) return new(cursor, [], false);
        var records = StationAdif.Parse(adif, settings.Call, settings.Grid);
        if (records.Count == 0 || records.Count > PageSize || count < records.Count)
            throw new InvalidDataException("QRZ FETCH record count mismatch.");
        long previous = cursor;
        foreach (var record in records)
        {
            if (!record.ExtraAdifFields.TryGetValue("APP_QRZLOG_LOGID", out var text) ||
                !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= previous)
                throw new InvalidDataException("QRZ FETCH did not return increasing log IDs; cursor retained.");
            previous = id;
        }
        return new(previous, records, count > records.Count || records.Count == PageSize);
    }

    public async Task<bool> PushAsync(QsoRecord record, CancellationToken token)
    {
        var payload = record.Clone();
        payload.ExtraAdifFields.Remove("APP_QRZLOG_LOGID");
        payload.ExtraAdifTypes.Remove("APP_QRZLOG_LOGID");
        var response = await RequestAsync("INSERT", new("ADIF", StationLogbookService.FormatAdif(payload)), token);
        RequireOk(response);
        if (ParseCount(response) != 1 || !long.TryParse(response.GetValueOrDefault("LOGID"), out long id) || id <= 0)
            throw new InvalidDataException("QRZ did not confirm an inserted record.");
        return true;
    }

    private async Task<Dictionary<string,string>> RequestAsync(string action, KeyValuePair<string,string> field, CancellationToken token)
    {
        using var content = new FormUrlEncodedContent([new("KEY", settings.Token), new("ACTION", action), field]);
        using var response = await http.PostAsync(settings.Endpoint, content, token);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(token));
    }

    internal static Dictionary<string,string> Parse(string body)
    {
        var fields = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in body.Trim().Split('&'))
        {
            int equals = part.IndexOf('=');
            if (equals <= 0) throw new InvalidDataException("Invalid QRZ response.");
            if (!fields.TryAdd(WebUtility.UrlDecode(part[..equals]), WebUtility.UrlDecode(part[(equals + 1)..])))
                throw new InvalidDataException("Duplicate QRZ response field.");
        }
        return fields;
    }

    private static int ParseCount(Dictionary<string,string> fields) =>
        int.TryParse(fields.GetValueOrDefault("COUNT"), NumberStyles.None, CultureInfo.InvariantCulture, out int count) && count >= 0 ?
            count : throw new InvalidDataException("Invalid QRZ count.");

    private static void RequireOk(Dictionary<string,string> response)
    {
        if (response.GetValueOrDefault("RESULT") != "OK")
            throw new InvalidDataException("QRZ rejected the operation; verify access key, subscription, duplicate and logbook date range. Cursor retained.");
    }
}
