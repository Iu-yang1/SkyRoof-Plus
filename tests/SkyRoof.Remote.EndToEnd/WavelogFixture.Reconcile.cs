using System.Net;
using System.Text;
using System.Text.Json;

internal sealed partial class WavelogFixture
{
    private string comment = "", received = "", qslSent = "";
    private int remoteDeleted;
    internal string RemoteComment => Volatile.Read(ref comment);
    internal string RemoteQslSent => Volatile.Read(ref qslSent);
    internal bool RemoteDeleted => Volatile.Read(ref remoteDeleted) != 0;
    internal void SetRemoteComment(string value) => Volatile.Write(ref comment, value);
    internal void SetRemoteReport(string value) => Volatile.Write(ref received, value);

    private object ContactSnapshot() => new
    {
        id = 2, station_id = 1, call = "K2NEW", band = "20m", mode = "FT8",
        qso_date = "2026-11-26 12:35:00", comment = RemoteComment,
        rst_rcvd = Volatile.Read(ref received), qsl_sent = RemoteQslSent, qsl_rcvd = ""
    };

    private async Task RespondSearchAsync(HttpListenerContext context)
    {
        if (context.Request.QueryString["station_id"] != "1")
            throw new InvalidDataException("Unexpected Wavelog contact search.");
        await WriteJsonAsync(context, new { data = RemoteDeleted || context.Request.QueryString["callsign"] != "K2NEW" ? Array.Empty<object>() : new[] { ContactSnapshot() }, meta = new { has_more = false } });
    }

    private async Task RespondContactAsync(HttpListenerContext context)
    {
        if (RemoteDeleted) { context.Response.StatusCode = 404; return; }
        switch (context.Request.HttpMethod)
        {
            case "GET":
                await WriteJsonAsync(context, new { data = ContactSnapshot() }); break;
            case "PATCH":
                using (var input = await JsonDocument.ParseAsync(context.Request.InputStream))
                    foreach (var field in input.RootElement.EnumerateObject())
                        switch (field.Name)
                        {
                            case "comment": SetRemoteComment(field.Value.GetString() ?? ""); break;
                            case "rst_rcvd": SetRemoteReport(field.Value.GetString() ?? ""); break;
                            case "qsl_sent": Volatile.Write(ref qslSent, field.Value.GetString() ?? ""); break;
                            default: throw new InvalidDataException("Unexpected patch field " + field.Name);
                        }
                await WriteJsonAsync(context, new { data = ContactSnapshot() }); break;
            case "DELETE":
                Interlocked.Exchange(ref remoteDeleted, 1); context.Response.StatusCode = 204; break;
            default: context.Response.StatusCode = 405; break;
        }
    }

    private static async Task WriteJsonAsync(HttpListenerContext context, object body)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body));
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
    }
}
