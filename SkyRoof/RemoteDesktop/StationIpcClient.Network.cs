using System.Net.Http.Headers;
using Grpc.Net.Client;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient
{
    internal static StationIpcClient ConnectRemote(Uri origin, string token)
    {
        if (!origin.IsAbsoluteUri || (origin.Scheme != Uri.UriSchemeHttps &&
            !(origin.IsLoopback && origin.Scheme == Uri.UriSchemeHttp)) ||
            origin.UserInfo.Length != 0 || origin.AbsolutePath != "/" ||
            origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new ArgumentException("Station origin must be HTTPS or loopback HTTP.");
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("An access token is required.");
        string id = NewSession();
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.Add("x-skyroof-client", id);
        try
        {
            var channel = GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpClient = http, DisposeHttpClient = true,
                MaxReceiveMessageSize = StationRpcLimits.MessageBytes, MaxSendMessageSize = StationRpcLimits.MessageBytes
            });
            return new StationIpcClient(channel, id);
        }
        catch { http.Dispose(); throw; }
    }
}
