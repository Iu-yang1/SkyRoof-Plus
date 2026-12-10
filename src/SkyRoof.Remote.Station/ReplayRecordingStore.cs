using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.Replay;

namespace SkyRoof.Remote.Station;

public sealed class ReplayRecordingStore
{
    private readonly SemaphoreSlim _uploadGate = new(1, 1);
    internal string Root { get; }
    private readonly Func<string, string> _resolveRecording;

    internal ReplayRecordingStore(string root, Func<string, string> resolveRecording)
    {
        Root = Path.GetFullPath(root);
        _resolveRecording = resolveRecording;
    }

    internal static string Id(string value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id.ToString("N") :
        throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid replay identifier."));

    private string UploadPath(string id) => Path.Combine(Root, "recordings", Id(id) + ".iq");

    internal async Task<ReplayUploadReceipt> UploadAsync(ReplayUpload request, CancellationToken token)
    {
        if (request.TotalBytes <= 0 || request.Offset < 0 || request.Offset > request.TotalBytes ||
            request.Data.Length > 1024 * 1024 || request.Data.Length > request.TotalBytes - request.Offset)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid recording upload chunk."));
        string path = UploadPath(request.RecordingId);
        await _uploadGate.WaitAsync(token);
        try { return await WriteChunkAsync(path, request, token); }
        finally { _uploadGate.Release(); }
    }

    private static async Task<ReplayUploadReceipt> WriteChunkAsync(string path, ReplayUpload request, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new IOException("Invalid recording directory."));
        long total = request.TotalBytes;
        if (File.Exists(path))
        {
            if (new FileInfo(path).Length != total) throw Conflict();
            return Receipt(total, total);
        }
        string part = path + ".part", lengthPath = path + ".length";
        if (File.Exists(lengthPath))
        {
            if (!long.TryParse(await File.ReadAllTextAsync(lengthPath, token), out long expected) || expected != total)
                throw Conflict();
        }
        else
        {
            await File.WriteAllTextAsync(lengthPath, total.ToString(System.Globalization.CultureInfo.InvariantCulture), token);
        }
        long received;
        await using (var stream = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 65536, true))
        {
            received = stream.Length;
            if (received > total) throw Conflict();
            if (received == request.Offset && request.Data.Length > 0)
            {
                stream.Position = received;
                await stream.WriteAsync(request.Data.Memory, token);
                await stream.FlushAsync(token);
                received = stream.Length;
            }
        }
        if (received == total)
        {
            File.Move(part, path);
            File.Delete(lengthPath);
        }
        return Receipt(received, total);
    }

    private static ReplayUploadReceipt Receipt(long received, long total) =>
        new() { ReceivedBytes = received, TotalBytes = total, Complete = received == total };

    private static RpcException Conflict() => new(new Status(StatusCode.FailedPrecondition, "Recording ID already has a different length."));

    internal string Resolve(ReplayInput input)
    {
        if (input.StationRecording.Length > 0)
            return _resolveRecording(input.StationRecording);
        string uploaded = UploadPath(input.RecordingId);
        if (!File.Exists(uploaded)) throw new RpcException(new Status(StatusCode.NotFound, "Complete recording upload first."));
        return uploaded;
    }

    internal IReadOnlyList<string> ResolveSources(ReplayInput input) => input.Segments.Count == 0 ? [Resolve(input)] :
        input.Segments.Select(segment => segment.Input is not null && segment.Input.Segments.Count == 0
            ? Resolve(segment.Input) : throw new ArgumentException("Nested segment chains are unsupported.")).ToArray();

    internal ReplayRecordingInfo Inspect(ReplayInput input)
    {
        var paths = ResolveSources(input);
        var resolved = input.Clone();
        if (resolved.StationRecording.Length > 0 || resolved.Segments.Count > 0)
        {
            string key = string.Join("|", paths.Select(path => { var info = new FileInfo(path); return $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}"; }));
            resolved.RecordingId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16)).ToString("N");
        }
        else resolved.RecordingId = Id(resolved.RecordingId);
        using var reader = ReplaySourceFactory.Open(resolved, paths);
        return new()
        {
            Input = resolved, SampleCount = reader.SampleCount, SampleRate = reader.Format.SampleRate,
            MetadataJson = JsonSerializer.Serialize(reader.Metadata, new JsonSerializerOptions(JsonSerializerDefaults.Web))
        };
    }

    private string StatusPath(string id) => Path.Combine(Root, "jobs", Id(id) + ".status.json");

    internal void CreateAttempt(ReplayJob job, ReplayStart request)
    {
        string path = StatusPath(job.AttemptId);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new IOException("Invalid job directory."));
        File.WriteAllText(Path.Combine(Root, "jobs", job.AttemptId + ".request.json"), JsonFormatter.Default.Format(request));
        string part = path + ".tmp";
        try
        {
            File.WriteAllText(part, JsonFormatter.Default.Format(job));
            File.Move(part, path);
        }
        finally { File.Delete(part); }
    }

    internal ReplayStart Request(string id)
    {
        string path = Path.Combine(Root, "jobs", Id(id) + ".request.json");
        return JsonParser.Default.Parse<ReplayStart>(File.ReadAllText(path));
    }

    internal ReplayJob Status(string id)
    {
        string path = StatusPath(id);
        if (!File.Exists(path)) throw new RpcException(new Status(StatusCode.NotFound, "Replay attempt not found."));
        return ReadStatus(path);
    }

    internal ReplayJobList List()
    {
        var result = new ReplayJobList();
        string jobs = Path.Combine(Root, "jobs");
        if (!Directory.Exists(jobs)) return result;
        foreach (string path in Directory.EnumerateFiles(jobs, "*.status.json")
            .OrderByDescending(File.GetLastWriteTimeUtc).Take(200))
            result.Jobs.Add(ReadStatus(path));
        return result;
    }

    private static ReplayJob ReadStatus(string path)
    {
        // The initial record is immutable. Prefer the atomically published terminal
        // record, while retaining support for older in-place status records.
        string terminal = Path.ChangeExtension(path, ".terminal.json");
        if (File.Exists(terminal)) path = terminal;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return JsonParser.Default.Parse<ReplayJob>(reader.ReadToEnd());
    }

    internal string ArchivePath(string attempt) 
    {
        var job = Status(attempt);
        return Path.Combine(Root, "OfflineReplay", Id(job.SessionId), Id(job.RecordingId), Id(job.AttemptId));
    }

    internal ReplayPage Results(ReplayPageRequest request)
    {
        string filename = request.Stream switch
        {
            "frames" => "frames.jsonl",
            "raw-frames" => "raw-frames.jsonl",
            "products" => "products.jsonl",
            "spectrum" => "spectrum.jsonl",
            _ when IsDerivedName(request.Stream) => request.Stream,
            _ => throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown result stream."))
        };
        string path = Path.Combine(ArchivePath(request.AttemptId), filename);
        var page = new ReplayPage { NextCursor = request.Cursor };
        if (!File.Exists(path)) return page;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (request.Cursor < 0 || request.Cursor > file.Length)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid result cursor."));
        file.Position = request.Cursor;
        byte[] bytes = new byte[(int)Math.Min(262144, file.Length - file.Position)];
        file.ReadExactly(bytes);
        int start = 0;
        while (page.Lines.Count < 100)
        {
            int end = Array.IndexOf(bytes, (byte)10, start);
            if (end < 0) break; // Never advance past a partially written JSON line.
            string line = Encoding.UTF8.GetString(bytes, start, end - start).TrimEnd('\r');
            if (line.Length > 0) page.Lines.Add(line);
            start = end + 1;
            page.NextCursor = request.Cursor + start;
            if (start == bytes.Length) break;
        }
        if (bytes.Length == 262144 && page.NextCursor == request.Cursor)
            throw new InvalidDataException("A result line exceeds the page byte budget.");
        return page;
    }

    internal static bool IsDerivedName(string name) =>
        name.Length == 47 && name.StartsWith("reparsed-", StringComparison.Ordinal) && name.EndsWith(".jsonl", StringComparison.Ordinal) &&
        Guid.TryParseExact(name[9..^6], "N", out _) && Path.GetFileName(name) == name;

    internal string ArtifactPath(ReplayArtifactRequest request)
    {
        string name = request.Name;
        if (name == "request.json")
        {
            _ = Status(request.AttemptId);
            string frozen = Path.Combine(Root, "jobs", Id(request.AttemptId) + ".request.json");
            if (!File.Exists(frozen)) throw new RpcException(new Status(StatusCode.NotFound, "Frozen replay request not found."));
            return frozen;
        }
        if (Path.GetFileName(name) != name || Path.GetExtension(name).ToLowerInvariant() is not
            (".jpg" or ".png" or ".wav" or ".txt" or ".jsonl" or ".log" or ".json" or ".csv" or ".kiss" or ".pcap"))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid replay artifact name."));
        string path = Path.Combine(ArchivePath(request.AttemptId), name);
        if (!File.Exists(path)) throw new RpcException(new Status(StatusCode.NotFound, "Replay artifact not found."));
        return path;
    }
}
