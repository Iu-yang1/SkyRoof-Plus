using System.Net;
using System.Net.Http;
using System.Text.Json;
using SkyRoof.RemoteDesktop;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class DesktopCameraClientTests
{
    [Fact]
    public async Task ProfilesAndSnapshotUseEscapedTokenAndPtzUsesTypedJson()
    {
        using var fixture = new CameraFixture();
        using var http = new HttpClient(fixture) { BaseAddress = new Uri("https://station.example") };
        var camera = new DesktopCameraClient(http);
        var profile = Assert.Single(await camera.ProfilesAsync(CancellationToken.None));
        Assert.True(profile.Media2);
        Assert.Equal(new byte[] { 1, 2, 3 }, await camera.SnapshotAsync(profile, CancellationToken.None));
        Assert.EndsWith("profile=one%26two&media2=true", fixture.LastUri);
        await camera.MoveAsync(profile.Token, -0.1, 0, 0, CancellationToken.None);
        Assert.EndsWith("/ptz/relative", fixture.LastUri);
        using var body = JsonDocument.Parse(fixture.Body);
        Assert.Equal("one&two", body.RootElement.GetProperty("profile").GetString());
        Assert.Equal(-0.1, body.RootElement.GetProperty("pan").GetDouble());
        await camera.StopAsync(profile.Token, CancellationToken.None);
        Assert.EndsWith("/ptz/stop", fixture.LastUri);
    }

    [Fact]
    public async Task VideoUsesSameAuthenticatedHttpClientAndEscapedProfile()
    {
        using var fixture = new CameraFixture();
        using var http = new HttpClient(fixture) { BaseAddress = new Uri("https://station.example") };
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "test-token");
        using var reply = await new DesktopCameraClient(http).OpenVideoAsync(new("one&two", "Test", true), CancellationToken.None);
        Assert.EndsWith("/video?profile=one%26two&media2=true", fixture.LastUri);
        Assert.Equal("Bearer test-token", fixture.Authorization);
        Assert.Equal(new byte[] { 1, 2, 3 }, await reply.Content.ReadAsByteArrayAsync());
    }

    private sealed class CameraFixture : HttpMessageHandler
    {
        internal string? Authorization { get; private set; }
        internal string LastUri { get; private set; } = "";
        internal string Body { get; private set; } = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization = request.Headers.Authorization?.ToString();
            LastUri = request.RequestUri?.AbsoluteUri ?? "";
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            HttpContent content = LastUri.EndsWith("/profiles", StringComparison.Ordinal)
                ? new StringContent("""[{"token":"one&two","name":"Test","media2":true}]""", System.Text.Encoding.UTF8, "application/json")
                : new ByteArrayContent([1, 2, 3]);
            if (LastUri.Contains("/video?", StringComparison.Ordinal))
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }
}
