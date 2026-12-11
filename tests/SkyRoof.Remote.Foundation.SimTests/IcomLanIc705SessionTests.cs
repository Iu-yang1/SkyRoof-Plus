using System.Net;
using System.Net.Sockets;
using SkyRoof.Remote.Foundation.IcomLan;

internal static class IcomLanIc705SessionTests
{
    public static void Run() => RunAsync().GetAwaiter().GetResult();

    private static async Task RunAsync()
    {
        using var radio = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        int port = (radio.Client.LocalEndPoint as IPEndPoint ??
            throw new InvalidOperationException("Fake IC-705 is not bound.")).Port;
        var fake = new IcomLanCivWriteRadio(radio, 0xA4);
        Task serve = fake.RunIc705Async(ct);
        await using var replacement = IcomLanCivSocket.Reserve("127.0.0.1", port);
        await using (var socket = IcomLanCivSocket.Reserve("127.0.0.1", port))
        {
            await socket.ConnectAsync("127.0.0.1", port, ct);
            var cat = new IcomLanSatelliteCat(socket, 0xA4, singleReceiver: true);
            await VerifySettingsAsync(cat, ct);
            await cat.SetPttAsync(true, ct);
            try
            {
                await cat.ParameterAsync("AF_GAIN", false, null, 0, 0, ct);
                throw new InvalidOperationException("Missing readback was accepted.");
            }
            catch (TimeoutException) { }
            if (!socket.QueryFailureTask.IsCompleted)
                throw new InvalidOperationException("Timed-out session was not retired.");
            try
            {
                await cat.ReadPttAsync(ct);
                throw new InvalidOperationException("Retired session accepted a new query.");
            }
            catch (IOException) { }
        }
        await replacement.ConnectAsync("127.0.0.1", port, ct);
        var recovered = new IcomLanSatelliteCat(replacement, 0xA4, singleReceiver: true);
        if (!await recovered.ReadPttAsync(ct))
            throw new InvalidOperationException("Expected outstanding PTT.");
        await recovered.SetPttAsync(false, ct);
        await VerifyMismatchedReadbackAsync(recovered, ct);
        await serve;
        Console.WriteLine("PASS: IC-705 UDP settings, timeout retirement, replacement PTT release and readback mismatch.");
    }

    private static async Task VerifySettingsAsync(IcomLanSatelliteCat cat, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { ("AF_GAIN", "128"), ("WLAN_MOD_LEVEL", "255"),
            ("DATA_OFF_MOD", "WLAN"), ("DATA_MOD", "WLAN") })
        {
            if (await cat.ParameterAsync(key, false, value, 0, 0, ct) != value)
                throw new InvalidOperationException("IC-705 parameter not confirmed: " + key);
        }
    }

    private static async Task VerifyMismatchedReadbackAsync(IcomLanSatelliteCat cat, CancellationToken ct)
    {
        try
        {
            await cat.ParameterAsync("AF_GAIN", false, "130", 0, 0, ct);
            throw new InvalidOperationException("Mismatched AF gain was accepted.");
        }
        catch (IOException error) when (error.Message.Contains("readback differs", StringComparison.Ordinal)) { }
        if (await cat.ParameterAsync("AF_GAIN", false, null, 0, 0, ct) != "131")
            throw new InvalidOperationException("Actual IC-705 setting was not returned.");
    }
}
