using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

internal sealed class HardwareConfigurationHttpProbe : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "skyroof-hardware-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(folder, "supervisor.json");
    private const string Endpoint = "/api/v1/admin/hardware/";

    internal void Configure(ProcessStartInfo host)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath, """
            {"Processes":[
              {"Name":"Device","Executable":"device.dll","Environment":{"SKYROOF_CAT_PORT":"4532","SKYROOF_ICOM_LAN_PASSWORD":"private-test-value"}},
              {"Name":"Station","Environment":{}},{"Name":"Media","Environment":{}},
              {"Name":"Dsp","Environment":{}},{"Name":"Host","Environment":{}}]}
            """);
        host.Environment["SKYROOF_MANAGED_CONFIG_PATH"] = FilePath;
    }

    internal async Task VerifyAsync(HttpClient anon, HttpClient administrator)
    {
        Check((await anon.GetAsync(Endpoint)).StatusCode == HttpStatusCode.Unauthorized, "Anonymous configuration access.");
        var initial = await ReadAsync(administrator);
        string revision = ReadRevision(initial);
        Check(!initial.ToJsonString().Contains("private-test-value", StringComparison.Ordinal), "Password leaked.");
        var password = Field(initial, "SKYROOF_ICOM_LAN_PASSWORD");
        Check(password["configured"]?.GetValue<bool>() == true && password["value"] is null, "Secret metadata.");
        var response = await EditAsync(administrator, revision, "SKYROOF_CAT_PORT", "4534");
        Check(response.IsSuccessStatusCode, "Hardware write failed.");
        var saved = await ReadAsync(administrator);
        Check(ReadRevision(saved) != revision && Field(saved, "SKYROOF_CAT_PORT")["value"]?.GetValue<string>() == "4534", "Readback mismatch.");
        Check((await EditAsync(administrator, revision, "SKYROOF_CAT_PORT", "4535")).StatusCode == HttpStatusCode.Conflict, "Stale edit overwrote file.");
        string current = ReadRevision(saved);
        Check((await EditAsync(administrator, current, "SKYROOF_CAT_PORT", "70000")).StatusCode == HttpStatusCode.BadRequest, "Invalid port accepted.");
        Check((await EditAsync(administrator, current, "SKYROOF_ROTATOR_AZ_MIN", "500")).StatusCode == HttpStatusCode.BadRequest, "Inverted travel accepted.");
        Check((await EditAsync(administrator, current, "SKYROOF_DEVICE_PIPE", "different")).StatusCode == HttpStatusCode.BadRequest, "IPC boundary editable.");
        await VerifyViewerAsync(administrator, current);
        var persisted = JsonNode.Parse(File.ReadAllText(FilePath));
        Check(persisted?["Processes"]?[0]?["Executable"]?.GetValue<string>() == "device.dll", "Executable changed.");
        Check(persisted?["Processes"]?[0]?["Environment"]?["SKYROOF_CAT_PORT"]?.GetValue<string>() == "4534", "Value not persisted.");
        Check(persisted?["Processes"]?[0]?["Environment"]?["SKYROOF_ICOM_LAN_PASSWORD"]?.GetValue<string>() == "private-test-value", "Unrelated password changed.");
        Console.WriteLine("PASS: authenticated persisted hardware configuration, secret masking, stale revision and disk readback.");
    }

    private static async Task VerifyViewerAsync(HttpClient admin, string revision)
    {
        const string password = "ExampleViewerPassword!123";
        var created = await admin.PostAsJsonAsync("/api/v1/admin/users", new { userName = "hardware-viewer", password, role = "Viewer" });
        created.EnsureSuccessStatusCode();
        using var viewer = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = admin.BaseAddress };
        (await viewer.PostAsJsonAsync("/api/v1/auth/login", new { userName = "hardware-viewer", password })).EnsureSuccessStatusCode();
        Check((await viewer.GetAsync(Endpoint)).StatusCode == HttpStatusCode.Forbidden, "Viewer accessed hardware config.");
        Check((await EditAsync(viewer, revision, "SKYROOF_CAT_PORT", "4536")).StatusCode == HttpStatusCode.Forbidden, "Viewer modified config.");
    }

    private static async Task<JsonNode> ReadAsync(HttpClient client) =>
        JsonNode.Parse(await client.GetStringAsync(Endpoint)) ?? throw new InvalidDataException("Missing configuration snapshot.");

    private static string ReadRevision(JsonNode snapshot) =>
        snapshot["revision"]?.GetValue<string>() ?? throw new InvalidDataException("Missing revision.");

    private static JsonNode Field(JsonNode snapshot, string key) =>
        snapshot["fields"]?.AsArray().Single(x => x?["key"]?.GetValue<string>() == key)
        ?? throw new InvalidDataException("Missing field: " + key);

    private static Task<HttpResponseMessage> EditAsync(HttpClient client, string revision, string key, string value) =>
        client.PostAsJsonAsync(Endpoint, new { revision, process = "Device", key, value });

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    public void Dispose()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
    }
}
