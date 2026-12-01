using System.Globalization;
using System.Net.Http.Json;

namespace SkyRoof.RemoteDesktop;

internal sealed record DesktopTelemetryProduct
{
    public Guid Id { get; init; }
    public string Format { get; init; } = "";
    public string Label { get; init; } = "";
    public int Received { get; init; }
    public int Expected { get; init; }
    public bool Complete { get; init; }
    public bool Final { get; init; }
    public int Revision { get; init; }
    public DateTimeOffset Utc { get; init; }

    public override string ToString() => $"{Utc.UtcDateTime:HH:mm:ss} UTC · {Label} · {Received}/{Expected} · {(Final ? Complete ? "complete" : "partial" : "receiving")} · r{Revision}";
}

internal sealed record DesktopTelemetryPage(int Norad, string Day, DesktopTelemetryProduct[] Items, string? Next);

internal sealed class DesktopTelemetryMediaClient(HttpClient http)
{
    internal async Task<DesktopTelemetryPage> ListAsync(int norad, DateTime utcDay, string? before, CancellationToken token)
    {
        string day = utcDay.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string route = $"/api/v1/dsp/telemetry/products?norad={norad.ToString(CultureInfo.InvariantCulture)}&day={day}&limit=30";
        if (before is not null) route += "&before=" + Uri.EscapeDataString(before);
        var result = await http.GetFromJsonAsync<DesktopTelemetryPage>(route, token)
            ?? throw new InvalidDataException("Empty media catalog.");
        if (result.Norad != norad || result.Day != day)
            throw new InvalidDataException("Media catalog belongs to a different satellite or day.");
        return result;
    }

    internal Task<byte[]> ReadAsync(DesktopTelemetryProduct product, CancellationToken token)
    {
        if (product.Id == Guid.Empty || product.Format is not ("jpg" or "png" or "wav" or "txt"))
            throw new InvalidDataException("Unknown telemetry media product.");
        return http.GetByteArrayAsync($"/api/v1/dsp/telemetry/product/{product.Id:N}/{product.Format}?revision={product.Revision.ToString(CultureInfo.InvariantCulture)}", token);
    }
}
