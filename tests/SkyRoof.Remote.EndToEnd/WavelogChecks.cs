using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SkyRoof.RemoteDesktop;
using SkyRoof.Remote.Ipc;

internal static class WavelogChecks
{
    private const string Sync = "/api/v1/station/logbook/external-sync";
    private const string Import = "/api/v1/station/logbook/import";

    internal static async Task RunAsync(string pipe, HttpClient anonymous, HttpClient admin, WavelogFixture fixture)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        using var client = new StationIpcClient(pipe);
        const string adif = "<CALL:5>K3WEB<QSO_DATE:8>20261126<TIME_ON:6>123600<BAND:3>40m<MODE:2>CW<EOR>";
        var request = new { content = adif, fallbackStationCall = "K1ABC" };
        using var denied = await anonymous.PostAsJsonAsync(Import, request, ct);
        if (denied.StatusCode != HttpStatusCode.Unauthorized)
            throw new InvalidDataException("Anonymous ADIF import accepted.");
        for (int i = 0; i < 2; i++)
        {
            using var imported = await admin.PostAsJsonAsync(Import, request, ct);
            imported.EnsureSuccessStatusCode();
        }
        var history = await client.SearchQsoAsync(new QsoSearch { Call = "K3WEB" }, ct);
        if (history.Records.Count != 1) throw new InvalidDataException("Web import duplicated record.");
        using var failure = await admin.PostAsJsonAsync(Sync, new { }, ct);
        if (failure.StatusCode != HttpStatusCode.Conflict || fixture.Posts != 1)
            throw new InvalidDataException("Wavelog failed response was not propagated.");
        var afterFailure = await client.SearchQsoAsync(new QsoSearch { Call = "K2NEW" }, ct);
        if (afterFailure.Records.Count != 1) throw new InvalidDataException("Committed pull lost on failed push.");
        var retry = await client.SyncExternalLogAsync(ct);
        if (retry.Pulled != 0 || retry.Pushed != 2 || fixture.Accepted != 2 || retry.HasMore)
            throw new InvalidDataException("Wavelog retry lost, replayed or echoed contacts.");
        using var empty = await admin.PostAsJsonAsync(Sync, new { }, ct);
        empty.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await empty.Content.ReadAsStringAsync(ct));
        if (doc.RootElement.TryGetProperty("pushed", out var pushed) && pushed.GetInt32() != 0)
            throw new InvalidDataException("Web sync replayed acknowledged push.");
        if (fixture.Posts != 3) throw new InvalidDataException("Wavelog push cursor did not persist.");
        Console.WriteLine("PASS: Web atomic ADIF import, Wavelog incremental pull/push, duplicate suppression, failed response retry and shared desktop/Web checkpoint.");
    }

    internal static async Task VerifyRestartAsync(string pipe, WavelogFixture fixture)
    {
        using var client = new StationIpcClient(pipe);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var result = await client.SyncExternalLogAsync(timeout.Token);
        if (result.Pulled != 0 || result.Pushed != 0 || fixture.Accepted != 2 || result.RemoteCursor != 2)
            throw new InvalidDataException("Station restart lost Wavelog checkpoints.");
        Console.WriteLine("PASS: Wavelog cursor and delivery journal survive Station restart.");
    }
}
