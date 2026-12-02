using System.Net.Http.Json;
using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;

internal static class QrzChecks
{
    internal static async Task RunAsync(string pipe, HttpClient admin, WavelogFixture fixture)
    {
        using var client = new StationIpcClient(pipe);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        await client.SaveQsoAsync(new QsoRecord { Id = Guid.NewGuid().ToString("N"), Call = "K1NEW",
            StationCall = "K9QRZ", Mode = "FT8", Band = "20m", UtcMilliseconds = 1795696500000 }, ct);
        var result = await client.SyncExternalLogAsync(ct, "qrz");
        if (result.Pulled != 1 || result.Pushed != 1 || result.RemoteCursor != 100 ||
            fixture.QrzPosts != 1 || result.Profiles.Single().ProfileId != 123)
            throw new InvalidDataException("QRZ pull/push or independent profile cursor failed.");
        using var retry = await admin.PostAsJsonAsync("/api/v1/station/logbook/external-sync", new { provider = "qrz" }, ct);
        retry.EnsureSuccessStatusCode();
        if (fixture.QrzPosts != 1 || (await client.SearchQsoAsync(new QsoSearch { Call = "K8OLD" }, ct)).Records.Count != 1)
            throw new InvalidDataException("QRZ duplicate or echo detected.");
        Console.WriteLine("PASS: QRZ form protocol, log ID cursor, separate profile, native and Web incremental sync.");
    }
}
