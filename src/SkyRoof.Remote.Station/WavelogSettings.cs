using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Grpc.Core;

namespace SkyRoof.Remote.Station;

internal sealed record WavelogSettings(Uri Endpoint, string Token, int Profile, string Call)
{
    internal string Peer => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        Endpoint.AbsoluteUri + "|" + Profile.ToString(CultureInfo.InvariantCulture) + "|" + Call)));

    internal static WavelogSettings Load()
    {
        string url = Environment.GetEnvironmentVariable("SKYROOF_WAVELOG_QSO_URL") ?? "";
        string token = Environment.GetEnvironmentVariable("SKYROOF_WAVELOG_TOKEN") ?? "";
        string call = (Environment.GetEnvironmentVariable("SKYROOF_WAVELOG_STATION_CALL") ?? "").Trim().ToUpperInvariant();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != "https" && !(endpoint.IsLoopback && endpoint.Scheme == "http")) ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 ||
            !endpoint.AbsolutePath.EndsWith("/api/v2/qso", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(token) || call.Length < 3 || !call.Any(char.IsAsciiDigit) ||
            !call.All(c => char.IsAsciiLetterOrDigit(c) || c == '/') ||
            !int.TryParse(Environment.GetEnvironmentVariable("SKYROOF_WAVELOG_PROFILE_ID"), out int profile) || profile <= 0)
            throw new RpcException(new Status(StatusCode.FailedPrecondition,
                "Configure Station Wavelog HTTPS QSO URL, token, station profile ID and callsign."));
        return new(endpoint, token, profile, call);
    }
}
