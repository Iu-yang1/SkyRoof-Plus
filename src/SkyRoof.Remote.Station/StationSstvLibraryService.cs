using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;

namespace SkyRoof.Remote.Station;

// Station owns the shared inventory. Never key the radio or alter the editor
// when an exchange is saved. Each explicit save creates an independent entry.
internal sealed class StationSstvLibraryService : StationSstvLibrary.StationSstvLibraryBase
{
    private readonly object gate = new();
    private readonly string root = ResolveRoot();

    private static string ResolveRoot()
    {
        var trackingPath = Environment.GetEnvironmentVariable("SKYROOF_TRACKING_JOB_FILE");
        if (!string.IsNullOrWhiteSpace(trackingPath))
            return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(trackingPath))!, "sstv-library");
        string pipe = Environment.GetEnvironmentVariable("SKYROOF_STATION_PIPE") ?? "skyroof-station-core";
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(pipe)))[..16];
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SkyRoof", "Remote", "sstv-library-" + hash);
    }

    private string EntryPath(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var key))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid SSTV library ID."));
        return Path.Combine(root, key.ToString("N"));
    }

    private static SstvLibraryEntry Metadata(string directory)
    {
        string file = Path.Combine(directory, "metadata.pb");
        if (!File.Exists(file))
            throw new RpcException(new Status(StatusCode.NotFound, "SSTV library entry not found."));
        return SstvLibraryEntry.Parser.ParseFrom(File.ReadAllBytes(file));
    }

    public override Task<SstvLibraryList> List(SstvLibraryQuery request, ServerCallContext context)
    {
        lock (gate)
        {
            var result = new SstvLibraryList();
            if (!Directory.Exists(root)) return Task.FromResult(result);
            var entries = Directory.EnumerateDirectories(root)
                .Where(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _))
                .Select(Metadata).OrderByDescending(entry => entry.CreatedUtcMs);
            result.Entries.AddRange(entries);
            return Task.FromResult(result);
        }
    }

    public override Task<SstvLibraryStored> Get(SstvLibraryKey request, ServerCallContext context)
    {
        lock (gate)
        {
            string directory = EntryPath(request.Id);
            var entry = Metadata(directory);
            var data = File.ReadAllBytes(Path.Combine(directory, "exchange.json"));
            return Task.FromResult(new SstvLibraryStored { Entry = entry, ExchangeJson = ByteString.CopyFrom(data) });
        }
    }

    public override Task<SstvLibraryEntry> Save(SstvLibraryUpload request, ServerCallContext context)
    {
        SstvExchange exchange;
        try { exchange = SstvExchange.Parse(request.ExchangeJson.Span); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
        { throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message)); }
        var entry = new SstvLibraryEntry
        {
            Id = Guid.NewGuid().ToString("N"), Name = exchange.Name,
            HasTemplate = exchange.Template is not null, HasPicture = exchange.Picture is not null,
            CreatedUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        lock (gate)
        {
            Directory.CreateDirectory(root);
            string directory = EntryPath(entry.Id);
            string staged = directory + ".part";
            Directory.CreateDirectory(staged);
            try
            {
                File.WriteAllBytes(Path.Combine(staged, "exchange.json"), request.ExchangeJson.ToByteArray());
                File.WriteAllBytes(Path.Combine(staged, "metadata.pb"), entry.ToByteArray());
                Directory.Move(staged, directory);
            }
            finally { if (Directory.Exists(staged)) Directory.Delete(staged, true); }
        }
        return Task.FromResult(entry);
    }

    public override Task<SstvLibraryEntry> Delete(SstvLibraryKey request, ServerCallContext context)
    {
        lock (gate)
        {
            string directory = EntryPath(request.Id);
            var entry = Metadata(directory);
            // Hide the entry atomically before deleting its payload.
            string staged = directory + ".deleted";
            Directory.Move(directory, staged);
            Directory.Delete(staged, true);
            return Task.FromResult(entry);
        }
    }
}
