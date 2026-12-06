using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Grpc.Core;
using SkyRoof.RemoteDesktop;

internal static class SstvLibraryChecks
{
    internal static async Task RunAsync(string pipe, HttpClient anonymous, HttpClient admin)
    {
        using var client = new StationIpcClient(pipe);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        const string root = "/api/v1/station/sstv-library";
        byte[] data = Encoding.UTF8.GetBytes("""
            {"schema":1,"name":"Station SSTV fixture","picture":{"name":"test.png","mime":"image/png","data":"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aRZkAAAAASUVORK5CYII="}}
            """);
        using var forbidden = await anonymous.GetAsync(root, ct);
        if (forbidden.IsSuccessStatusCode) throw new InvalidDataException("Anonymous SSTV library access.");
        var saved = await client.SaveSstvLibraryAsync(data, ct);
        try
        {
            using var listing = await admin.GetAsync(root, ct);
            listing.EnsureSuccessStatusCode();
            if (!(await listing.Content.ReadAsStringAsync(ct)).Contains(saved.Id, StringComparison.Ordinal))
                throw new InvalidDataException("Native SSTV save not visible in Web.");
            using var response = await admin.GetAsync(root + "/" + saved.Id, ct);
            response.EnsureSuccessStatusCode();
            if (!(await response.Content.ReadAsByteArrayAsync(ct)).SequenceEqual(data))
                throw new InvalidDataException("Station exchange bytes changed.");
            using var upload = new ByteArrayContent(data);
            upload.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var webSaved = await admin.PostAsync(root, upload, ct);
            webSaved.EnsureSuccessStatusCode();
            var entries = await client.ListSstvLibraryAsync(ct);
            var web = entries.Entries.Single(entry => entry.Name == saved.Name && entry.Id != saved.Id);
            try
            {
                var fetched = await client.GetSstvLibraryAsync(web.Id, ct);
                if (!fetched.ExchangeJson.Span.SequenceEqual(data))
                    throw new InvalidDataException("Web exchange not readable from native client.");
            }
            finally { await client.DeleteSstvLibraryAsync(web.Id, ct); }
            using var deleted = await admin.DeleteAsync(root + "/" + saved.Id, ct);
            deleted.EnsureSuccessStatusCode();
            if ((await client.ListSstvLibraryAsync(ct)).Entries.Any(entry => entry.Id == saved.Id))
                throw new InvalidDataException("Web delete not visible from native client.");
            try { await client.SaveSstvLibraryAsync(Encoding.UTF8.GetBytes("{}"), ct); throw new InvalidDataException("Invalid exchange accepted."); }
            catch (RpcException error) when (error.StatusCode == StatusCode.InvalidArgument) { }
        }
        finally
        {
            try { await client.DeleteSstvLibraryAsync(saved.Id, ct); }
            catch (RpcException error) when (error.StatusCode == StatusCode.NotFound) { }
        }
        Console.WriteLine("PASS: Station SSTV shared native/Web inventory, byte preservation, authorization and delete.");
    }
}
