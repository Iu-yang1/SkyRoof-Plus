using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Dsp;

/// <summary>Measure concurrent production replay and archive paths against one shared
/// physical recording. Does not claim live RF coexistence or independent real passes.</summary>
internal static class ReplayConcurrentBenchmark
{
    private sealed record ChannelResult(string Archive, long Samples, int Rate, long Physical, long Cached, double Seconds,
        long Frames, long Verified, string VerifiedSha256, Dictionary<string, long> PacketTypes);
    private sealed record MemoryPoint(double Seconds, long WorkingSetBytes, long PrivateBytes, long ManagedHeapBytes);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static async Task RunAsync(string requestPath, string sourcePath, string root, int channels)
    {
        if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));
        var request = JsonParser.Default.Parse<ReplayStart>(File.ReadAllText(requestPath));
        if (request.Input is null || request.Profile is null || request.Input.Segments.Count > 0)
            throw new ArgumentException("Single recording and profile required.");
        if (request.HistoricalDoppler is not null && request.FrequencyTrack.Count == 0)
            throw new ArgumentException("Use a frozen historical trajectory.");
        Directory.CreateDirectory(root);
        using var pool = new ReplayReadPool();
        var leases = Enumerable.Range(0, channels).Select(_ => pool.Acquire("benchmark",
            () => ReplayIqReader.Open(sourcePath, request.Input.Format, request.Input.SampleRate,
                request.Input.BigEndian, request.Input.SwapIq, request.Input.MetadataJson))).ToArray();
        try { await MeasureAsync(request, sourcePath, root, leases); }
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    private static async Task MeasureAsync(ReplayStart request, string sourcePath, string root, IReplayIqSource[] leases)
    {
        using var process = Process.GetCurrentProcess();
        using var stop = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();
        TimeSpan cpu = process.TotalProcessorTime;
        long allocated = GC.GetTotalAllocatedBytes(true);
        var memory = new List<MemoryPoint>();
        Task sampler = SampleAsync(process, watch, memory, stop.Token);
        ChannelResult[] results;
        Guid session = Guid.NewGuid(), recording = Guid.NewGuid();
        try
        {
            results = await Task.WhenAll(leases.Select(lease => RunChannelAsync(request, root, lease, session, recording)));
        }
        finally
        {
            stop.Cancel();
            await sampler;
            watch.Stop();
        }
        process.Refresh();
        var report = new
        {
            sourceBytes = new FileInfo(sourcePath).Length, channelCount = leases.Length,
            wallSeconds = watch.Elapsed.TotalSeconds,
            aggregateRealtimeMultiplier = results.Sum(channel => channel.Samples / (double)channel.Rate) / watch.Elapsed.TotalSeconds,
            physicalReadSamples = results.Sum(channel => channel.Physical),
            cacheHitSamples = results.Sum(channel => channel.Cached),
            peakWorkingSetBytes = process.PeakWorkingSet64, privateBytes = process.PrivateMemorySize64,
            managedHeapBytes = GC.GetTotalMemory(false), allocatedBytes = GC.GetTotalAllocatedBytes(true) - allocated,
            cpuSeconds = (process.TotalProcessorTime - cpu).TotalSeconds,
            machine = new { Environment.ProcessorCount, Environment.OSVersion, Runtime = Environment.Version.ToString() },
            memory, channels = results,
            note = "Shared-source concurrent production replay; no live receiver, no UI, no claimed hardware-independent threshold."
        };
        string json = JsonSerializer.Serialize(report, Json);
        File.WriteAllText(Path.Combine(root, "concurrent-benchmark.json"), json);
        Console.WriteLine(json);
    }

    private static async Task SampleAsync(Process process, Stopwatch watch, List<MemoryPoint> memory, CancellationToken token)
    {
        try
        {
            while (true)
            {
                process.Refresh();
                memory.Add(new(watch.Elapsed.TotalSeconds, process.WorkingSet64, process.PrivateMemorySize64, GC.GetTotalMemory(false)));
                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static async Task<ChannelResult> RunChannelAsync(ReplayStart request, string root, IReplayIqSource reader, Guid session, Guid recording)
    {
        DateTimeOffset? utc = request.RecordingStartUtc.Length == 0 ? null :
            DateTimeOffset.Parse(request.RecordingStartUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();
        var identity = new ReplayIdentity(session, recording, Guid.NewGuid(), request.Profile.NoradId, utc);
        var options = new ReplayDecodeOptions(request.OffsetHz, request.HasBandwidthHz ? request.BandwidthHz : null,
            request.Conjugate, request.FirstSample, request.HasEndSample ? request.EndSample : null,
            request.HasPreRollSeconds ? request.PreRollSeconds : 2,
            FrequencyTrack: request.FrequencyTrack.Select(point => new ReplayFrequencyPoint(point.SampleIndex, point.OffsetHz)).ToArray(),
            AfcSearchHz: request.AfcSearchHz, AfcMinPeakDb: request.AfcMinPeakDb == 0 ? 8 : request.AfcMinPeakDb, AutoTune: request.AutoTune);
        using var control = new ReplayRunControl();
        var watch = Stopwatch.StartNew();
        string archive = await new TelemetryReplaySession(request.Profile, identity).RunArchivedAsync(reader, options, control, root);
        watch.Stop();
        long expected = options.EndSample ?? reader.SampleCount;
        if (reader.Position != expected || control.State != ReplayRunState.Completed)
            throw new InvalidDataException("Concurrent replay did not consume the selected range.");
        var counts = CountFrames(archive);
        var metrics = (IReplayReadMetrics)reader;
        return new(archive, expected - options.FirstSample, reader.Format.SampleRate, metrics.SourceReadSamples, metrics.CacheHitSamples,
            watch.Elapsed.TotalSeconds, counts.Frames, counts.Verified, counts.Digest, counts.Types);
    }

    private static (long Frames, long Verified, string Digest, Dictionary<string, long> Types) CountFrames(string archive)
    {
        long frames = 0, verified = 0;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var types = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string line in File.ReadLines(Path.Combine(archive, "frames.jsonl")))
        {
            using var doc = JsonDocument.Parse(line);
            var row = doc.RootElement;
            frames++;
            if (row.GetProperty("crcValid").ValueKind == JsonValueKind.True)
            {
                verified++;
                digest.AppendData(Encoding.ASCII.GetBytes(row.GetProperty("hex").GetString() + "\n"));
            }
            string key = string.Join("/", new[] { "framing", "parserId", "packetLayout", "packetType", "payloadStatus", "crcValid" }
                .Select(name => row.TryGetProperty(name, out var value) ? value.ToString() : ""));
            types[key] = types.GetValueOrDefault(key) + 1;
        }
        return (frames, verified, Convert.ToHexString(digest.GetHashAndReset()), types);
    }
}
