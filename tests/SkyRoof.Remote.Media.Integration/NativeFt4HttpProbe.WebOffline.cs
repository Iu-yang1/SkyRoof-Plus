using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

internal static partial class NativeFt4HttpProbe
{
    private static async Task VerifyWebOfflineAsync(HttpClient anonymous, HttpClient admin, byte[] waveform, CancellationToken ct)
    {
        const string path = "/api/v1/dsp/offline/slot?mode=FT4";
        var pcm = new byte[290304 * 2];
        waveform.CopyTo(pcm, 24000 * 2);
        using var bytes = new ByteArrayContent(pcm);
        bytes.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var denied = await anonymous.PostAsync(path, bytes, ct);
        if (denied.StatusCode != HttpStatusCode.Unauthorized)
            throw new InvalidDataException("Anonymous offline DSP accepted.");
        using var response = await admin.PostAsync(path, bytes, ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (!json.RootElement.GetProperty("messages").EnumerateArray().Any(m =>
            m.GetString()?.Contains("K1ABC", StringComparison.Ordinal) == true))
            throw new InvalidDataException("Web offline FT4 did not decode native waveform.");
        using var truncated = new ByteArrayContent(new byte[2]);
        using var invalid = await admin.PostAsync(path, truncated, ct);
        if (invalid.StatusCode != HttpStatusCode.BadRequest)
            throw new InvalidDataException("Incomplete Web AF slot accepted.");
        Console.WriteLine("PASS: authenticated binary Web offline FT4 -> Station -> DSP, exact waveform decode and malformed window rejection.");
    }
}
