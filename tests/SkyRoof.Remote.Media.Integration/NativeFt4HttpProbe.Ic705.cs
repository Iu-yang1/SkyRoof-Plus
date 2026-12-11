using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;

internal static partial class NativeFt4HttpProbe
{
    public static async Task RunIc705Async(NativeFt4ProcessPaths paths, string devicePipe, string suffix, CancellationToken ct)
    {
        string root = Path.Combine(Path.GetTempPath(), "skyroof-ic705-e2e-" + suffix);
        Directory.CreateDirectory(root);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = new Uri("http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port);
        listener.Stop();
        var processes = new List<Process>();
        try
        {
            StartProcesses(paths, new Fixture(devicePipe, "skyroof-705-station-" + suffix,
                "skyroof-705-dsp-" + suffix, root, address), processes);
            using var anonymous = new HttpClient { BaseAddress = address };
            await WaitReadyAsync(anonymous, ct);
            await VerifyIc705HubAsync(address, ct);
        }
        finally
        {
            foreach (var process in processes)
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            foreach (var process in processes)
            {
                await process.WaitForExitAsync();
                process.Dispose();
            }
            await DeleteFixtureAsync(root);
        }
    }

    private static async Task VerifyIc705HubAsync(Uri address, CancellationToken ct)
    {
        using var cookies = new HttpClientHandler { CookieContainer = new CookieContainer() };
        using var admin = new HttpClient(cookies) { BaseAddress = address };
        using var login = await admin.PostAsJsonAsync("/api/v1/auth/login",
            new { userName = User, password = Password }, ct);
        login.EnsureSuccessStatusCode();
        using var tokenReply = await admin.PostAsJsonAsync("/api/v1/auth/tokens", new { name = "ic705-fixture" }, ct);
        tokenReply.EnsureSuccessStatusCode();
        using var tokenDoc = JsonDocument.Parse(await tokenReply.Content.ReadAsStringAsync(ct));
        string token = tokenDoc.RootElement.GetProperty("token").GetString()!;
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(address, "/hub/control"), options =>
                options.AccessTokenProvider = () => Task.FromResult<string?>(token)).Build();
        await hub.StartAsync(ct);
        var status = await ReadIc705HubWhenReadyAsync(hub, ct);
        if (status.GetProperty("radioModel").GetString() != "IC-705" ||
            status.GetProperty("actualPtt").GetBoolean())
            throw new InvalidDataException("Web hub did not expose recovered IC-705 RX.");
        await VerifyIc705HubParametersAsync(hub, ct);
        Console.WriteLine("PASS: authenticated SignalR JSON client -> Host -> Station -> Device -> IC-705 UDP.");
    }

    private static async Task<JsonElement> ReadIc705HubWhenReadyAsync(HubConnection hub, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        while (true)
        {
            try { return await hub.InvokeAsync<JsonElement>("GetCatReadback", deadline.Token); }
            catch (Microsoft.AspNetCore.SignalR.HubException)
            { await Task.Delay(100, deadline.Token); }
        }
    }

    private static async Task VerifyIc705HubParametersAsync(HubConnection hub, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { ("AF_GAIN", "201"), ("WLAN_MOD_LEVEL", "190"),
            ("DATA_OFF_MOD", "WLAN"), ("DATA_MOD", "WLAN"), ("FIXED_EDGE", "432000200 433000200") })
        {
            var request = new { parameter = key, sub = false, value, range = 17, edge = 3 };
            var written = await hub.InvokeAsync<JsonElement>("WriteRadioParameter", request, ct);
            var actual = await hub.InvokeAsync<JsonElement>("ReadRadioParameter", request, ct);
            if (written.GetProperty("value").GetString() != value || actual.GetProperty("value").GetString() != value)
                throw new InvalidDataException("IC-705 Web readback mismatch: " + key);
        }
    }
}
