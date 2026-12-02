using System.Text.Json;
using VE3NEA;

namespace SkyRoof.RemoteDesktop;

internal enum DesktopStationMode { Standalone, ServerWorkspace, RemoteClient, StandaloneIpc }

internal sealed class DesktopStationSettings
{
    public DesktopStationMode Mode { get; set; }
    public string StationId { get; set; } = "alpha";
    public string StationPipe { get; set; } = "skyroof-alpha-station";
    public string HostOrigin { get; set; } = "http://127.0.0.1:8076";
    // Empty means the same HTTPS origin, except the default split local listeners.
    public string WebOrigin { get; set; } = "";
    internal string EffectiveWebOrigin
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(WebOrigin)) return WebOrigin;
            var uri = new Uri(HostOrigin);
            return Mode == DesktopStationMode.RemoteClient && uri.IsLoopback &&
                uri.Scheme == Uri.UriSchemeHttp && uri.Port == 8077
                ? new UriBuilder(uri) { Port = 8076 }.Uri.GetLeftPart(UriPartial.Authority)
                : HostOrigin;
        }
    }
    public string ConfigurationFile { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SkyRoofRemote", "data", "alpha", "supervisor.json");
    internal string ServiceName => "SkyRoofRemote-" + StationId;

    internal static string FileName => Path.Combine(Utils.GetUserDataFolder(), "RemoteStation.json");

    // Legacy command-line entry is an in-memory override, not a separate application.
    internal static DesktopStationSettings ResolveStartup(string[] arguments, string? path = null)
    {
        if (arguments is ["--remote-station", var pipe])
        {
            var profile = new DesktopStationSettings { Mode = DesktopStationMode.ServerWorkspace, StationPipe = pipe };
            profile.Validate();
            return profile;
        }
        return Load(path);
    }

    internal static DesktopStationSettings Load(string? path = null)
    {
        path ??= FileName;
        if (!File.Exists(path)) return new();
        var settings = JsonSerializer.Deserialize<DesktopStationSettings>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Empty remote station profile.");
        settings.Validate();
        return settings;
    }

    internal void Validate()
    {
        if (!Enum.IsDefined(Mode) || string.IsNullOrWhiteSpace(StationId) || StationId.Length > 32 ||
            !StationId.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
            string.IsNullOrWhiteSpace(StationPipe) || StationPipe.Length > 128 ||
            !StationPipe.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            throw new InvalidDataException("Invalid station ID, pipe or startup mode.");
        if (string.IsNullOrWhiteSpace(ConfigurationFile)) throw new InvalidDataException("Select a Supervisor configuration path.");
        ValidateOrigin(HostOrigin);
        if (!string.IsNullOrWhiteSpace(WebOrigin)) ValidateOrigin(WebOrigin);
    }

    private static void ValidateOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp)) ||
            uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException("Host origin must be HTTPS or local HTTP, without credentials or path.");
    }

    internal void Save(string? path = null)
    {
        Validate();
        path ??= FileName;
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidDataException("Invalid profile path."));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
