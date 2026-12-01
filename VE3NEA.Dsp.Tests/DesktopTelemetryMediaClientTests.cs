using System.Net;
using System.Net.Http;
using SkyRoof.RemoteDesktop;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class DesktopTelemetryMediaClientTests
{
    [Fact]
    public async Task CatalogUsesUtcDateAndCursorAndDownloadsExactProduct()
    {
        using var handler = new FixtureHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://station.example") };
        var client = new DesktopTelemetryMediaClient(http);
        var page = await client.ListAsync(39444, new DateTime(2026, 11, 25), "older+cursor", CancellationToken.None);
        var product = Assert.Single(page.Items);
        Assert.Equal(2, product.Revision);
        Assert.False(product.Complete);
        Assert.True(product.Final);
        Assert.Equal("next", page.Next);
        Assert.Contains("norad=39444&day=20261125&limit=30&before=older%2Bcursor", handler.LastUri);
        Assert.Equal(new byte[] { 1, 2, 3 }, await client.ReadAsync(product, CancellationToken.None));
        Assert.EndsWith("/abcdef1234567890abcdef1234567890/wav?revision=2", handler.LastUri);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await client.ListAsync(123, new DateTime(2026, 11, 25), null, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.ReadAsync(product with { Format = "exe" }, CancellationToken.None));
    }

    private sealed class FixtureHandler : HttpMessageHandler
    {
        internal string LastUri { get; private set; } = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri?.AbsoluteUri ?? "";
            HttpContent content = LastUri.Contains("/products?", StringComparison.Ordinal)
                ? new StringContent("""{"norad":39444,"day":"20261125","items":[{"id":"abcdef12-3456-7890-abcd-ef1234567890","format":"wav","label":"Audio","received":2,"expected":3,"complete":false,"final":true,"revision":2,"utc":"2026-11-25T01:00:00Z"}],"next":"next"}""", System.Text.Encoding.UTF8, "application/json")
                : new ByteArrayContent([1, 2, 3]);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
