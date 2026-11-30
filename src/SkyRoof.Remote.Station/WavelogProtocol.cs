using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed class WavelogProtocol(HttpClient http, WavelogSettings settings)
{
    internal sealed record PullPage(long Cursor, IReadOnlyList<QsoRecord> Records, bool More);
    internal async Task<PullPage> PullAsync(long cursor, CancellationToken token)
    {
        var uri = new UriBuilder(settings.Endpoint)
        { Query = FormattableString.Invariant($"format=adif&station_id={settings.Profile}&since_id={cursor}&per_page=100") }.Uri;
        using var request = Request(HttpMethod.Get, uri);
        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var data = document.RootElement.GetProperty("data");
        int count = data.GetProperty("exported").GetInt32();
        if (count == 0) return new(cursor, [], false);
        long next = data.GetProperty("lastfetchedid").GetInt64();
        var records = StationAdif.Parse(data.GetProperty("adif").GetString() ?? "", settings.Call);
        if (next <= cursor || records.Count != count)
            throw new InvalidDataException("Wavelog export count or cursor mismatch.");
        return new(next, records, document.RootElement.GetProperty("meta").GetProperty("has_more").GetBoolean());
    }

    internal async Task<bool> PushAsync(QsoRecord record, CancellationToken token)
    {
        using var request = Request(HttpMethod.Post, settings.Endpoint);
        request.Content = JsonContent.Create(new
        {
            import_type = "adif", station_profile_id = settings.Profile,
            adif = StationLogbookService.FormatAdif(record)
        });
        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var data = document.RootElement.GetProperty("data");
        int imported = data.GetProperty("imported").GetInt32(), skipped = data.GetProperty("skipped").GetInt32();
        if (data.GetProperty("parsed").GetInt32() != 1 || imported + skipped != 1 ||
            imported is < 0 or > 1 || skipped is < 0 or > 1 ||
            data.GetProperty("messages").GetArrayLength() != 0)
            throw new InvalidDataException("Wavelog did not confirm a single import or duplicate; cursor unchanged.");
        return imported == 1;
    }

    private HttpRequestMessage Request(HttpMethod method, Uri uri)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Token);
        return request;
    }
}
