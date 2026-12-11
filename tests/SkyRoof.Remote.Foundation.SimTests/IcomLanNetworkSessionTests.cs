using SkyRoof.Remote.Foundation.IcomLan;

internal static class IcomLanNetworkSessionTests
{
    public static void Run()
    {
        RunAsync("IC-9700", 0xA2).GetAwaiter().GetResult();
        RunAsync("IC-705", 0xA4).GetAwaiter().GetResult();
    }

    private static async Task RunAsync(string model, byte address)
    {
        using var radio = new FakeIcomLanControlRadio { RadioName = model, CivAddress = address };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task fakeRadio = radio.RunAsync(timeout.Token);
        await using (var session = await IcomLanControlConnection.OpenAsync(
            new IcomLanConnectionOptions("127.0.0.1", radio.Port,
                "operator", "secret", "SkyRoof")
                { LocalCivPort = 41002, LocalAudioPort = 41003, PreferredTxRate = 48000 }, timeout.Token))
        {
            if (session.LocalSid == 0 || session.RemoteSid != 0xAABBCCDD ||
                session.Capabilities is not { } caps || caps.RadioName != model || caps.CivAddress != address ||
                session.NegotiatedRxRate != 48000 || session.NegotiatedTxRate != 48000 ||
                session.NegotiatedTxCodec != 4 ||
                session.RemoteCivPort != 50002 || session.RemoteAudioPort != 50003)
                throw new InvalidOperationException("Independent control session failed radio handshake.");
        }
        await fakeRadio;
        Console.WriteLine($"PASS: {model} UDP greeting, login, rotated token, capabilities and media grant.");
    }
}
