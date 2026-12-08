using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using SkyRoof.Orbit.SgpNet;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.SignalBus;
using SkyRoof.RemoteDesktop;

internal static class Arica2Checks
{
    private const string Root = "/api/v1/dsp/arica2";

    internal sealed record WebClients(HttpClient Anonymous, HttpClient Admin, HttpClient Viewer);

    internal static async Task RunAsync(string pipe, string telemetryBus, TcpListener modem,
        WebClients web, FakeRigctld radio)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var ct = timeout.Token;
        using var client = new StationIpcClient(pipe);
        using var ring = new NamedSignalRing(telemetryBus, 64, 262144, 101);
        ring.ResetEpoch(102);
        using var denied = await web.Anonymous.GetAsync(Root + "/", ct);
        Require(denied.StatusCode == HttpStatusCode.Unauthorized, "ARICA-2 anonymous read allowed.");
        using var forbidden = await web.Viewer.PostAsJsonAsync(Root + "/send", new { operation = "image" }, ct);
        Require(forbidden.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, "ARICA-2 Viewer TX allowed.");

        await client.NewArica2CaptureAsync(ct);
        await client.ConfigureArica2Async(Configuration("image"), ct);
        using var read = await web.Admin.GetAsync(Root + "/", ct);
        read.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await read.Content.ReadAsStringAsync(ct));
        Require(doc.RootElement.GetProperty("configuration").GetProperty("callsign").GetString() == "JS1YSE"
            && doc.RootElement.GetProperty("groups").GetArrayLength() == 13
            && doc.RootElement.GetProperty("slots").GetArrayLength() == 20, "Native configuration not visible in HTTP workspace.");

        var request = CurrentFixture();
        await client.SetRadioAsync(DeviceOperation.DeviceResumeDigitalTx, 0, "", ct);
        await client.SetRadioAsync(DeviceOperation.DeviceRxMode, 0, "FM", ct);
        await client.SetRadioAsync(DeviceOperation.DeviceTxMode, 0, "FM", ct);
        var job = await client.StartTrackingAsync(request, false, ct);
        try
        {
            for (int i = 0; i < 40 && job.Latest?.NoradNumber != 68796; i++)
            {
                await Task.Delay(100, ct);
                job = await client.TrackingAsync(ct);
            }
            Require(job.Running && job.Latest?.NoradNumber == 68796, "Synthetic ARICA-2 tracking fixture unavailable.");
            await CheckImageAsync(client, modem, ring, radio, ct);
            await CheckMessageAsync(client, web.Admin, modem, ring, radio, ct);
        }
        finally
        {
            await client.StopArica2Async(CancellationToken.None);
            await client.StopTrackingAsync(job.JobId, CancellationToken.None);
        }
        Console.WriteLine("PASS: ARICA-2 native/Web shared state, role checks, image/message KISS uplink, CAT PTT release and CRC-valid downlink response.");
    }

    private static Arica2MissionConfiguration Configuration(string mission)
    {
        var now = DateTimeOffset.UtcNow;
        return new() { Callsign = "JS1YSE", Mission = mission,
            StartUtcMs = now.AddMinutes(-1).ToUnixTimeMilliseconds(),
            EndUtcMs = now.AddMinutes(3).ToUnixTimeMilliseconds(),
            Bt = .5, Amplitude = .5f, PreambleFlags = 32, TailFlags = 4, ExternalKiss = true };
    }

    private static TrackingRequest CurrentFixture()
    {
        // Deterministic current-epoch orbit, not an actual ARICA-2 ephemeris.
        var template = TrackingChecks.Request();
        var utc = DateTimeOffset.UtcNow;
        var epochDay = utc.DayOfYear + utc.TimeOfDay.TotalDays;
        string first = template.TleLine1[..2] + "68796" + template.TleLine1[7..18] +
            utc.ToString("yy", CultureInfo.InvariantCulture) + epochDay.ToString("000.00000000", CultureInfo.InvariantCulture) +
            template.TleLine1[32..68];
        string second = template.TleLine2[..2] + "68796" + template.TleLine2[7..68];
        first = Checksum(first); second = Checksum(second);
        var site = new SgpNetOrbitBackend().CreateTleTrack(first, second).PredictGeodetic(utc);
        return new() { TleLine1 = first, TleLine2 = second, LatitudeDegrees = site.LatitudeDegrees,
            LongitudeDegrees = ((site.LongitudeDegrees + 185) % 360 + 360) % 360 - 180,
            UtcUnixMilliseconds = utc.ToUnixTimeMilliseconds(), DownlinkHz = 436830000, UplinkHz = 436830000,
            CorrectDownlink = true, CorrectUplink = true, PointRotator = false };
    }

    private static string Checksum(string line) => line +
        (line.Sum(c => char.IsAsciiDigit(c) ? c - '0' : c == '-' ? 1 : 0) % 10).ToString(CultureInfo.InvariantCulture);

    private static async Task CheckImageAsync(StationIpcClient client, TcpListener modem,
        NamedSignalRing ring, FakeRigctld radio, CancellationToken ct)
    {
        int on = radio.Count("T 1"), off = radio.Count("T 0");
        var send = client.SendArica2Async(new Arica2SendRequest { Operation = "image", GroupIndex = 0,
            ConfirmedWindowEndUtcMs = DateTimeOffset.UtcNow.AddSeconds(14).ToUnixTimeMilliseconds() }, ct);
        await ReadCommandAsync(modem, "C00042F8BD80804A53315953450000000000000000C0", ct);
        var receipt = await send;
        Require(receipt.TxState == "AwaitingResponse" && receipt.Detail.Contains("queued-unverified", StringComparison.Ordinal),
            "External KISS must await response, not claim RF success: " + receipt.Detail);
        await CheckReleasedAsync(client, radio, on, off, ct);

        var packet = new byte[100];
        packet[0] = 0x76; packet[2] = 0x20;
        Publish(ring, packet, false);
        await Task.Delay(250, ct);
        Require((await client.ReadArica2Async(new(), ct)).ReceivedPackets == 0, "CRC-failed ARICA image accepted.");
        Publish(ring, packet, true);
        var snapshot = await WaitAsync(client, s => s.ReceivedPackets == 1, ct);
        Require(snapshot.HasSelectedCommandId && snapshot.SelectedCommandId == 0x76 && snapshot.Groups[0].Received == 1,
            "Image packet group/candidate not updated.");
        await client.StopArica2Async(ct);
    }

    private static async Task CheckMessageAsync(StationIpcClient client, HttpClient admin,
        TcpListener modem, NamedSignalRing ring, FakeRigctld radio, CancellationToken ct)
    {
        await client.ConfigureArica2Async(Configuration("message"), ct);
        int on = radio.Count("T 1"), off = radio.Count("T 0");
        var send = admin.PostAsJsonAsync(Root + "/send", new { operation = "upload", message = "AAA",
            confirmedWindowEndUtcMs = DateTimeOffset.UtcNow.AddSeconds(14).ToUnixTimeMilliseconds() }, ct);
        await ReadCommandAsync(modem, "C00042F8BD50004A53315953454141410000000000C0", ct);
        using var receipt = await send;
        receipt.EnsureSuccessStatusCode();
        await CheckReleasedAsync(client, radio, on, off, ct);
        Publish(ring, Convert.FromHexString("94A662B2A68A6094A662B2A688E103F0736176656420274141412720617420626F783A2031"), true);
        var snapshot = await WaitAsync(client, s => s.TxState == "ResponseObserved", ct);
        Require(snapshot.Slots[0].Callsign == "JS1YSE" && snapshot.Slots[0].Message == "AAA",
            "Official upload acknowledgment not associated with slot 1.");
        using var read = await admin.GetAsync(Root + "/", ct);
        read.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await read.Content.ReadAsStringAsync(ct));
        Require(doc.RootElement.GetProperty("slots")[0].GetProperty("message").GetString() == "AAA",
            "Native receive state not visible through HTTP.");
    }

    private static async Task ReadCommandAsync(TcpListener modem, string expectedHex, CancellationToken ct)
    {
        using var peer = await modem.AcceptTcpClientAsync(ct);
        byte[] expected = Convert.FromHexString(expectedHex);
        byte[] actual = new byte[expected.Length];
        await peer.GetStream().ReadExactlyAsync(actual, ct);
        Require(actual.SequenceEqual(expected), "External KISS payload differs from official vector (including no FCS).");
        // Keep the socket open until Station finishes its PTT hold.
        var tail = new byte[1];
        Require(await peer.GetStream().ReadAsync(tail, ct) == 0, "Unexpected extra KISS command.");
    }

    private static async Task CheckReleasedAsync(StationIpcClient client, FakeRigctld radio, int on, int off, CancellationToken ct)
    {
        var readback = await client.ReadRadioAsync(ct);
        Require(!readback.ActualPtt && readback.ActiveTransactionId.Length == 0 &&
            radio.Count("T 1") == on + 1 && radio.Count("T 0") == off + 1,
            "ARICA-2 did not perform exactly one owned CAT key/release.");
    }

    private static void Publish(NamedSignalRing ring, byte[] packet, bool valid)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { state = "frame", utc = DateTimeOffset.UtcNow,
            crcValid = valid, config = new { noradId = 68796 }, hex = Convert.ToHexString(packet) });
        ring.Publish(0, System.Diagnostics.Stopwatch.GetTimestamp(), 48000, 1, payload);
    }

    private static async Task<Arica2WorkspaceSnapshot> WaitAsync(StationIpcClient client,
        Func<Arica2WorkspaceSnapshot, bool> condition, CancellationToken ct)
    {
        for (int i = 0; i < 50; i++)
        {
            var state = await client.ReadArica2Async(new(), ct);
            if (condition(state)) return state;
            await Task.Delay(100, ct);
        }
        throw new InvalidDataException("ARICA-2 workspace did not observe expected response.");
    }

    private static void Require(bool valid, string message)
    { if (!valid) throw new InvalidDataException(message); }
}
