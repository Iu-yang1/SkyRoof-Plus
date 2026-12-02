using System.Net;
using System.Text;

internal sealed partial class WavelogFixture
{
    internal const string QrzKey = "qrz_fixture_only";
    internal string QrzEndpoint => new Uri(new Uri(Endpoint), "/qrz-api").AbsoluteUri;
    private int qrzPosts;
    internal int QrzPosts => Volatile.Read(ref qrzPosts);

    private async Task RespondQrzAsync(HttpListenerContext context)
    {
        using var reader = new StreamReader(context.Request.InputStream);
        var pairs = (await reader.ReadToEndAsync()).Split('&').Select(p => p.Split('=', 2))
            .ToDictionary(p => WebUtility.UrlDecode(p[0]), p => WebUtility.UrlDecode(p[1]), StringComparer.Ordinal);
        if (context.Request.HttpMethod != "POST" || pairs.GetValueOrDefault("KEY") != QrzKey)
        { context.Response.StatusCode = 401; return; }
        string result;
        switch (pairs.GetValueOrDefault("ACTION"))
        {
            case "FETCH":
                bool first = pairs["OPTION"] == "AFTERLOGID:1,MAX:100,TYPE:ADIF";
                if (!first && pairs["OPTION"] != "AFTERLOGID:101,MAX:100,TYPE:ADIF")
                    throw new InvalidDataException("QRZ cursor mismatch.");
                const string adif = "<CALL:5>K8OLD<QSO_DATE:8>20261126<TIME_ON:6>123400<BAND:3>20m<MODE:3>FT8<STATION_CALLSIGN:5>K9QRZ<APP_QRZLOG_LOGID:3>100<EOR>";
                result = first ? "RESULT=OK&COUNT=1&ADIF=" + WebUtility.UrlEncode(adif) : "RESULT=OK&COUNT=0";
                break;
            case "INSERT":
                if (pairs.ContainsKey("OPTION") || !pairs["ADIF"].Contains("<CALL:5>K1NEW", StringComparison.Ordinal))
                    throw new InvalidDataException("Unexpected QRZ overwrite or cross-profile push.");
                Interlocked.Increment(ref qrzPosts);
                result = "RESULT=OK&COUNT=1&LOGID=101";
                break;
            default: throw new InvalidDataException("Unexpected QRZ command.");
        }
        byte[] bytes = Encoding.UTF8.GetBytes(result);
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
    }
}
