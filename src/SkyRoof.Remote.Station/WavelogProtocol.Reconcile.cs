using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed partial class WavelogProtocol
{
    internal async Task<JsonElement?> ReadRemoteAsync(long id, CancellationToken token)
    {
        using var request = Request(HttpMethod.Get, ContactUri(id));
        using var response = await http.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return document.RootElement.GetProperty("data").Clone();
    }

    internal async Task<long> FindRemoteAsync(QsoRecord local, CancellationToken token)
    {
        string date = DateTimeOffset.FromUnixTimeMilliseconds(local.UtcMilliseconds).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        long match = 0;
        for (int page = 1; ; page++)
        {
            var uri = new UriBuilder(settings.Endpoint)
            {
                Query = FormattableString.Invariant($"station_id={settings.Profile}&callsign={Uri.EscapeDataString(local.Call)}&qso_since={date}&qso_until={date}&per_page=100&page={page}")
            }.Uri;
            using var request = Request(HttpMethod.Get, uri);
            using var response = await http.SendAsync(request, token);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            foreach (var remote in document.RootElement.GetProperty("data").EnumerateArray())
            {
                if (!WavelogFields.SameContact(local, remote, settings.Profile)) continue;
                if (match != 0) throw new InvalidDataException("Ambiguous remote contact; choose its ID explicitly.");
                match = remote.GetProperty("id").GetInt64();
            }
            if (!document.RootElement.GetProperty("meta").GetProperty("has_more").GetBoolean()) return match;
        }
    }

    internal async Task PatchRemoteAsync(long id, Dictionary<string,string> fields, CancellationToken token)
    {
        using var request = Request(HttpMethod.Patch, ContactUri(id));
        request.Content = JsonContent.Create(WavelogFields.PatchBody(fields));
        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
    }

    internal async Task DeleteRemoteAsync(long id, CancellationToken token)
    {
        using var request = Request(HttpMethod.Delete, ContactUri(id));
        using var response = await http.SendAsync(request, token);
        if (response.StatusCode != HttpStatusCode.NoContent)
        {
            response.EnsureSuccessStatusCode();
            throw new InvalidDataException("Wavelog did not confirm deletion with HTTP 204.");
        }
    }

    private Uri ContactUri(long id) => new(settings.Endpoint.AbsoluteUri + "/" + id.ToString(CultureInfo.InvariantCulture));
}
