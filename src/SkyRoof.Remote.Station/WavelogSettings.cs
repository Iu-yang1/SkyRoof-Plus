using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

internal sealed record WavelogSettings(Uri Endpoint, string Token, int Profile, string Call, string Grid = "", string Provider = "wavelog")
{
    internal string Peer => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        Endpoint.AbsoluteUri + "|" + Profile.ToString(CultureInfo.InvariantCulture) + "|" + Call +
        (Grid.Length == 0 ? "" : "|" + Grid) + (Provider == "wavelog" ? "" : "|" + Provider))));

    internal bool Matches(QsoRecord record) => record.StationCall == Call &&
        (Grid.Length == 0 || record.MyGrid.StartsWith(Grid, StringComparison.OrdinalIgnoreCase));

    internal static IReadOnlyList<WavelogSettings> LoadQrz()
    {
        string token = Environment.GetEnvironmentVariable("SKYROOF_QRZ_LOGBOOK_KEY") ?? "";
        string book = Environment.GetEnvironmentVariable("SKYROOF_QRZ_BOOK_ID") ?? "";
        if (string.IsNullOrWhiteSpace(token) || !int.TryParse(book, out int id) || id <= 0)
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Configure QRZ Logbook key and book ID."));
        string url = Environment.GetEnvironmentVariable("SKYROOF_QRZ_API_URL") ?? "https://logbook.qrz.com/api";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != "https" && !(endpoint.IsLoopback && endpoint.Scheme == "http")) ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid QRZ API URL."));
        return Validate([new(endpoint, token, id, Normalize(Environment.GetEnvironmentVariable("SKYROOF_QRZ_STATION_CALL")),
            Normalize(Environment.GetEnvironmentVariable("SKYROOF_QRZ_STATION_GRID")), "qrz")]);
    }

    internal static IReadOnlyList<WavelogSettings> LoadAll()
    {
        string url = Environment.GetEnvironmentVariable("SKYROOF_WAVELOG_QSO_URL") ?? "";
        string token = Environment.GetEnvironmentVariable("SKYROOF_WAVELOG_TOKEN") ?? "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != "https" && !(endpoint.IsLoopback && endpoint.Scheme == "http")) ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 ||
            !endpoint.AbsolutePath.EndsWith("/api/v2/qso", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(token))
            throw InvalidConfiguration();
        string json = Environment.GetEnvironmentVariable("SKYROOF_WAVELOG_PROFILES") ?? "";
        if (json.Length == 0)
        {
            if (!int.TryParse(Environment.GetEnvironmentVariable("SKYROOF_WAVELOG_PROFILE_ID"), out int profile))
                throw InvalidConfiguration();
            return Validate([new(endpoint, token, profile,
                Normalize(Environment.GetEnvironmentVariable("SKYROOF_WAVELOG_STATION_CALL")),
                Normalize(Environment.GetEnvironmentVariable("SKYROOF_WAVELOG_STATION_GRID")))]);
        }
        try
        {
            var profiles = JsonSerializer.Deserialize<ProfileEntry[]>(json, new JsonSerializerOptions
            { PropertyNameCaseInsensitive = true }) ?? [];
            return Validate(profiles.Select(p => new WavelogSettings(endpoint, token, p.Id, Normalize(p.Call), Normalize(p.Grid))).ToArray());
        }
        catch (JsonException) { throw InvalidConfiguration(); }
    }

    private static string Normalize(string? value) => (value ?? "").Trim().ToUpperInvariant();
    private sealed record ProfileEntry(int Id, string? Call, string? Grid);

    private static IReadOnlyList<WavelogSettings> Validate(WavelogSettings[] profiles)
    {
        if (profiles.Length == 0 || profiles.Select(p => p.Profile).Distinct().Count() != profiles.Length ||
            profiles.Any(p => p.Profile <= 0 || p.Call.Length < 3 || !p.Call.Any(char.IsAsciiDigit) ||
                !p.Call.All(c => char.IsAsciiLetterOrDigit(c) || c == '/') ||
                (p.Grid.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(p.Grid, "^[A-R]{2}[0-9]{2}([A-X]{2}([0-9]{2})?)?$"))))
            throw InvalidConfiguration();
        foreach (var p in profiles)
            if (profiles.Any(q => q.Profile != p.Profile && q.Call == p.Call &&
                (p.Grid.StartsWith(q.Grid, StringComparison.Ordinal) || q.Grid.StartsWith(p.Grid, StringComparison.Ordinal))))
                throw new RpcException(new Status(StatusCode.InvalidArgument, "Wavelog profile callsign/grid selectors overlap."));
        return profiles;
    }

    private static RpcException InvalidConfiguration() => new(new Status(StatusCode.FailedPrecondition,
        "Configure Station Wavelog HTTPS QSO URL, token and non-overlapping profile callsign/grid selectors."));
}
