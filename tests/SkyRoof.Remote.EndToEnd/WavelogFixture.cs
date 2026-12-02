using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

internal sealed partial class WavelogFixture : IAsyncDisposable
{
    internal const string Token = "wl2_fixture_only";
    private readonly HttpListener listener = new();
    private readonly Task worker;
    private int posts;
    private int accepted;
    private int failNext = 1;
    private int stopping;
    internal string Endpoint { get; }
    internal int Posts => Volatile.Read(ref posts);
    internal int Accepted => Volatile.Read(ref accepted);

    internal WavelogFixture()
    {
        using var port = new TcpListener(IPAddress.Loopback, 0);
        port.Start();
        string origin = "http://127.0.0.1:" + ((IPEndPoint)port.LocalEndpoint).Port;
        port.Stop();
        Endpoint = origin + "/index.php/api/v2/qso";
        listener.Prefixes.Add(origin + "/");
        listener.Start();
        worker = ServeAsync();
    }

    private async Task ServeAsync()
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch (HttpListenerException) when (Volatile.Read(ref stopping) != 0 || !listener.IsListening) { return; }
            catch (ObjectDisposedException) { return; }
            try { await RespondAsync(context); }
            finally { context.Response.Close(); }
        }
    }

    private async Task RespondAsync(HttpListenerContext context)
    {
        var req = context.Request;
        if (req.Url?.AbsolutePath == "/qrz-api")
        { await RespondQrzAsync(context); return; }
        if (req.Headers["Authorization"] != "Bearer " + Token)
        { context.Response.StatusCode = 401; return; }
        if (req.Url?.AbsolutePath == "/index.php/api/v2/qso/2")
        { await RespondContactAsync(context); return; }
        if (req.Url?.AbsolutePath != "/index.php/api/v2/qso")
        { context.Response.StatusCode = 404; return; }
        if (req.HttpMethod == "GET" && req.QueryString["format"] is null)
        { await RespondSearchAsync(context); return; }
        object body;
        if (req.HttpMethod == "GET")
        {
            if (req.QueryString["format"] != "adif" || req.QueryString["station_id"] != "1")
                throw new InvalidDataException("Wavelog pull parameters differ from API contract.");
            bool first = req.QueryString["since_id"] == "0";
            body = new { data = new { exported = first ? 2 : 0, lastfetchedid = 2,
                adif = first ? RemoteAdif : null }, meta = new { has_more = false } };
        }
        else if (req.HttpMethod == "POST")
        {
            Interlocked.Increment(ref posts);
            using var input = await JsonDocument.ParseAsync(req.InputStream);
            var json = input.RootElement;
            if (json.GetProperty("station_profile_id").GetInt32() != 1 ||
                json.GetProperty("import_type").GetString() != "adif")
                throw new InvalidDataException("Wavelog push parameters differ from API contract.");
            string adif = json.GetProperty("adif").GetString() ?? "";
            if (!adif.Contains("<CALL:4>W1AW", StringComparison.Ordinal) &&
                !adif.Contains("<CALL:5>K3WEB", StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected Wavelog echo or cross-profile push.");
            if (Interlocked.Exchange(ref failNext, 0) == 1)
            { context.Response.StatusCode = 503; return; }
            Interlocked.Increment(ref accepted);
            context.Response.StatusCode = 201;
            body = new { data = new { parsed = 1, imported = 1, skipped = 0, messages = Array.Empty<string>() } };
        }
        else { context.Response.StatusCode = 405; return; }
        context.Response.ContentType = "application/json";
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body));
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
    }

    private const string RemoteAdif =
        "<CALL:4>W1AD<QSO_DATE:8>20261126<TIME_ON:6>123400<BAND:3>23m<MODE:4>MFSK<SUBMODE:3>Q65<STATION_CALLSIGN:5>K1ABC<EOR>" +
        "<CALL:5>K2NEW<QSO_DATE:8>20261126<TIME_ON:6>123500<BAND:3>20m<MODE:3>FT8<STATION_CALLSIGN:5>K1ABC<EOR>";

    public async ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref stopping, 1);
        listener.Close();
        try { await worker; }
        catch (HttpListenerException) when (Volatile.Read(ref stopping) != 0) { }
    }
}
