using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

internal static partial class NativeFt4HttpProbe
{
    private static async Task VerifyWebDetachedAsync(HttpClient anonymous, HttpClient admin,
        Uri address, string accessToken, CancellationToken ct)
    {
        const string route = "/api/v1/station/auto-jobs";
        var request = new { mode = "FT4", call = "K1ABC", grid = "FN42", target = "W1XYZ",
            attempts = 2, frequencyHz = 435_550_000L, audioHz = 1500, gain = 0.5f, odd = false };
        using var denied = await anonymous.PostAsJsonAsync(route, request, ct);
        if (denied.StatusCode != HttpStatusCode.Unauthorized) throw new InvalidDataException("Anonymous detached TX allowed.");
        using var cookieDenied = await admin.PostAsJsonAsync(route, request, ct);
        if (cookieDenied.StatusCode != HttpStatusCode.Forbidden) throw new InvalidDataException("Detached TX accepted without access token.");

        string id;
        using (var first = new HttpClient { BaseAddress = address })
        {
            first.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await first.PostAsJsonAsync(route, request, ct);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            id = doc.RootElement.GetProperty("jobId").GetString() ?? throw new InvalidDataException("Missing detached job ID.");
        }

        try
        {
            using var active = await admin.GetAsync(route + "/active", ct);
            active.EnsureSuccessStatusCode();
            using var current = JsonDocument.Parse(await active.Content.ReadAsStringAsync(ct));
            if (current.RootElement.GetProperty("job").GetProperty("jobId").GetString() != id)
                throw new InvalidDataException("Browser did not recover the detached job.");
            await VerifyOtherOperatorDeniedAsync(admin, address, id, ct);
            using var events = await admin.GetAsync(route + "/" + id + "/events?after=0", ct);
            events.EnsureSuccessStatusCode();
            using var page = JsonDocument.Parse(await events.Content.ReadAsStringAsync(ct));
            if (page.RootElement.GetProperty("status").GetProperty("jobId").GetString() != id)
                throw new InvalidDataException("Detached event history references another job.");
        }
        finally
        {
            using var stop = await admin.PostAsync(route + "/" + id + "/stop", null, ct);
            stop.EnsureSuccessStatusCode();
            using var result = JsonDocument.Parse(await stop.Content.ReadAsStringAsync(ct));
            if (result.RootElement.GetProperty("running").GetBoolean())
                throw new InvalidDataException("Browser stop did not complete.");
        }
        using var inactive = await admin.GetAsync(route + "/active", ct);
        inactive.EnsureSuccessStatusCode();
        using var empty = JsonDocument.Parse(await inactive.Content.ReadAsStringAsync(ct));
        if (empty.RootElement.GetProperty("job").ValueKind != JsonValueKind.Null)
            throw new InvalidDataException("Stopped job was reported as active.");
        Console.WriteLine("PASS: authenticated Web detached start, initiating HTTP client disposal, active job recovery, events and explicit stop.");
    }

    private static async Task VerifyOtherOperatorDeniedAsync(HttpClient admin, Uri address, string id, CancellationToken ct)
    {
        const string route = "/api/v1/station/auto-jobs";
        const string user = "detached-other-operator";
        const string password = "OtherFixturePassword!2026";
        using var created = await admin.PostAsJsonAsync("/api/v1/admin/users",
            new { userName = user, password, role = "Operator" }, ct);
        created.EnsureSuccessStatusCode();
        using var other = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() })
            { BaseAddress = address };
        using var login = await other.PostAsJsonAsync("/api/v1/auth/login", new { userName = user, password }, ct);
        login.EnsureSuccessStatusCode();
        using var active = await other.GetAsync(route + "/active", ct);
        active.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await active.Content.ReadAsStringAsync(ct));
        if (doc.RootElement.GetProperty("job").ValueKind != JsonValueKind.Null)
            throw new InvalidDataException("Other operator can discover a foreign job.");
        using var events = await other.GetAsync(route + "/" + id + "/events?after=0", ct);
        using var stop = await other.PostAsync(route + "/" + id + "/stop", null, ct);
        if (events.StatusCode != HttpStatusCode.Forbidden || stop.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidDataException("Other operator can read or stop a foreign job.");
    }
}
