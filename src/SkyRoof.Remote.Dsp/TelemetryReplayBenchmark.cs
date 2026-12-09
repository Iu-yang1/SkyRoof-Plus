using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Dsp;

/// <summary>Run the actual replay modem/archiver in a separate process, never the live receiver.
/// A benchmark reports measured throughput; it does not assert a hardware-independent speed.</summary>
internal static class TelemetryReplayBenchmark
{
    internal static async Task RunAsync(string requestPath, string sourcePath, string archiveRoot)
    {
        var request = JsonParser.Default.Parse<ReplayStart>(File.ReadAllText(requestPath));
        if (request.Input is null || request.Profile is null || request.Input.Segments.Count != 0)
            throw new ArgumentException("Benchmark requires a single recording and a protocol profile.");
        if (request.HistoricalDoppler is not null && request.FrequencyTrack.Count == 0)
            throw new ArgumentException("Use the Station-frozen request with historical frequency knots.");
        using var pool = new ReplayReadPool();
        using var reader = pool.Acquire("benchmark", () => ReplayIqReader.Open(sourcePath,
            request.Input.Format, request.Input.SampleRate, request.Input.BigEndian,
            request.Input.SwapIq, request.Input.MetadataJson));
        var utc = request.RecordingStartUtc.Length == 0 ? (DateTimeOffset?)null :
            DateTimeOffset.Parse(request.RecordingStartUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();
        var id = new ReplayIdentity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), request.Profile.NoradId, utc);
        var options = new ReplayDecodeOptions(request.OffsetHz,
            request.HasBandwidthHz ? request.BandwidthHz : null, request.Conjugate,
            request.FirstSample, request.HasEndSample ? request.EndSample : null,
            request.HasPreRollSeconds ? request.PreRollSeconds : 2,
            FrequencyTrack: request.FrequencyTrack.Select(p => new ReplayFrequencyPoint(p.SampleIndex, p.OffsetHz)).ToArray(),
            AfcSearchHz: request.AfcSearchHz, AfcMinPeakDb: request.AfcMinPeakDb == 0 ? 8 : request.AfcMinPeakDb, AutoTune: request.AutoTune);
        using var control = new ReplayRunControl();
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, args) => { args.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            using var process = Process.GetCurrentProcess();
            long allocated = GC.GetTotalAllocatedBytes(true);
            TimeSpan cpu = process.TotalProcessorTime;
            var watch = Stopwatch.StartNew();
            string directory = await new TelemetryReplaySession(request.Profile, id)
                .RunArchivedAsync(reader, options, control, archiveRoot, cancellationToken: cancellation.Token);
            watch.Stop();
            process.Refresh();
            long samples = (options.EndSample ?? reader.SampleCount) - options.FirstSample;
            double duration = samples / (double)reader.Format.SampleRate;
            long valid = 0, frames = 0;
            foreach (string line in File.ReadLines(Path.Combine(directory, "frames.jsonl")))
            {
                using var doc = JsonDocument.Parse(line);
                frames++;
                if (doc.RootElement.GetProperty("crcValid").ValueKind == JsonValueKind.True) valid++;
            }
            var metrics = (IReplayReadMetrics)reader;
            var report = new
            {
                sourceBytes = new FileInfo(sourcePath).Length, samples, sampleRate = reader.Format.SampleRate,
                recordingSeconds = duration, wallSeconds = watch.Elapsed.TotalSeconds,
                realtimeMultiplier = duration / Math.Max(watch.Elapsed.TotalSeconds, 1e-9),
                cpuSeconds = (process.TotalProcessorTime - cpu).TotalSeconds,
                peakWorkingSetBytes = process.PeakWorkingSet64, privateBytes = process.PrivateMemorySize64,
                managedHeapBytes = GC.GetTotalMemory(false), allocatedBytes = GC.GetTotalAllocatedBytes(true) - allocated,
                physicalReadSamples = metrics.SourceReadSamples, cacheHitSamples = metrics.CacheHitSamples,
                frames, crcValidFrames = valid, state = control.State.ToString(), archive = directory,
                note = "Unpaced production replay including optional AFC and archive; no live RX concurrency measured."
            };
            string json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            File.WriteAllText(Path.Combine(directory, "benchmark.json"), json);
            Console.WriteLine(json);
        }
        finally { Console.CancelKeyPress -= cancel; }
    }
}
