using System.Net.Http.Json;

namespace SkyRoof.RemoteDesktop;

internal sealed record DesktopCameraProfile(string Token, string Name, bool Media2)
{
    public override string ToString() => $"{Name} ({(Media2 ? "Media2" : "Media1")})";
}

internal sealed record DesktopCameraDevice(string Endpoint, string Scope);
internal sealed record DesktopCameraDiscovery(DesktopCameraDevice[] Devices);

internal sealed class DesktopCameraClient(HttpClient http)
{
    private const string Root = "/api/v1/camera/";

    internal async Task<DesktopCameraProfile[]> ProfilesAsync(CancellationToken token) =>
        await http.GetFromJsonAsync<DesktopCameraProfile[]>(Root + "profiles", token) ?? [];

    internal async Task<DesktopCameraDiscovery> DiscoverAsync(CancellationToken token)
    {
        using var result = await http.PostAsync(Root + "discover", null, token);
        result.EnsureSuccessStatusCode();
        return await result.Content.ReadFromJsonAsync<DesktopCameraDiscovery>(cancellationToken: token) ?? new([]);
    }

    internal Task<byte[]> SnapshotAsync(DesktopCameraProfile profile, CancellationToken token) =>
        http.GetByteArrayAsync(Root + "snapshot?profile=" + Uri.EscapeDataString(profile.Token) +
            "&media2=" + (profile.Media2 ? "true" : "false"), token);

    internal async Task<HttpResponseMessage> OpenVideoAsync(DesktopCameraProfile profile, CancellationToken token)
    {
        var reply = await http.GetAsync(Root + "video?profile=" + Uri.EscapeDataString(profile.Token) +
            "&media2=" + (profile.Media2 ? "true" : "false"), HttpCompletionOption.ResponseHeadersRead, token);
        try
        {
            reply.EnsureSuccessStatusCode();
            if (reply.Content.Headers.ContentType?.MediaType != "video/mp4")
                throw new InvalidDataException("Station did not return an MP4 camera stream.");
            return reply;
        }
        catch { reply.Dispose(); throw; }
    }

    internal Task MoveAsync(string profile, double pan, double tilt, double zoom, CancellationToken token) =>
        CommandAsync("relative", new { profile, pan, tilt, zoom }, token);

    internal Task StopAsync(string profile, CancellationToken token) =>
        CommandAsync("stop", new { profile }, token);

    private async Task CommandAsync(string action, object request, CancellationToken token)
    {
        using var reply = await http.PostAsJsonAsync(Root + "ptz/" + action, request, token);
        reply.EnsureSuccessStatusCode();
    }
}
