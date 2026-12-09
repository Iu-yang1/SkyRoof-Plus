using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.Replay;

namespace SkyRoof.Remote.Dsp;

public sealed class DspTelemetryReplayService(DspReplayJobs jobs) : DspTelemetryReplay.DspTelemetryReplayBase
{
    public override Task<ReplayJob> Start(DspReplayStart request, ServerCallContext context) =>
        Task.FromResult(jobs.Start(request));

    public override Task<ReplayBatchReply> StartGroup(DspReplayGroupStart request, ServerCallContext context) =>
        Task.FromResult(jobs.StartGroup(request));

    public override Task<ReplayJob> Status(ReplayJobKey request, ServerCallContext context) =>
        Task.FromResult(jobs.Get(request.AttemptId).Snapshot());

    public override Task<ReplayJob> Control(ReplayControl request, ServerCallContext context) =>
        Task.FromResult(jobs.Get(request.AttemptId).Control(request.Operation));

    public override async Task<ReplaySpectrumReply> Spectrum(DspReplayViewport request, ServerCallContext context)
    {
        try
        {
            return await Task.Run(() => Scan(request, context.CancellationToken), context.CancellationToken);
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
    }

    public override async Task<ReplayDerivedResult> Reparse(DspReplayReparseRequest request, ServerCallContext context)
    {
        try
        {
            var definition = string.IsNullOrWhiteSpace(request.DefinitionJson) ? null :
                VE3NEA.SkyTlm.Telemetry.TelemetryDefinition.Parse(request.DefinitionJson);
            string name = $"reparsed-{Guid.NewGuid():N}.jsonl";
            long count = await TelemetryFrameReparse.RunDefinitionAsync(request.ArchiveDirectory,
                Path.Combine(request.ArchiveDirectory, name), definition, context.CancellationToken);
            return new ReplayDerivedResult { Name = name, FrameCount = count };
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or
            InvalidOperationException or FormatException or System.Text.Json.JsonException or NotSupportedException)
        { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
    }

    internal static ReplaySpectrumReply Scan(DspReplayViewport request, CancellationToken token)
    {
        var v = request.Viewport;
        using var reader = ReplaySourceFactory.Open(v.Input, request.SourcePaths.Count > 0 ? request.SourcePaths.ToArray() : [request.SourcePath]);
        int fft = v.FftSize == 0 ? 1024 : v.FftSize;
        int rows = v.Rows == 0 ? 128 : v.Rows;
        if ((long)fft * rows > 512 * 1024) throw new ArgumentException("Select a smaller spectrum viewport.");
        var reply = new ReplaySpectrumReply { SampleRate = reader.Format.SampleRate, FftSize = fft };
        ReplaySpectrum.Scan(reader, new(v.FirstSample, v.EndSample == 0 ? reader.SampleCount : v.EndSample, fft, rows),
            row =>
            {
                var line = new ReplaySpectrumLine { FirstSample = row.FirstSample, EndSample = row.EndSample };
                line.Dbfs.AddRange(row.Dbfs);
                reply.Rows.Add(line);
            }, token);
        return reply;
    }
}

public sealed class DspReplayJobs : IDisposable
{
    private readonly ConcurrentDictionary<string, DspReplayJob> _active = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ReplayReadPool _pool = new();

    internal static ReplayIqReader Open(string path, ReplayInput input) =>
        ReplayIqReader.Open(path, input.Format, input.SampleRate, input.BigEndian, input.SwapIq, input.MetadataJson);

    private DspReplayJob Prepare(DspReplayStart input)
    {
        DspReplayJob job;
        try
        {
            var paths = input.SourcePaths.Count > 0 ? input.SourcePaths.ToArray() : [input.SourcePath];
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                string.Join("|", paths) + "|" + Convert.ToBase64String(input.Request.Input.ToByteArray()))));
            var reader = _pool.Acquire(key, () => ReplaySourceFactory.Open(input.Request.Input, paths));
            try { job = new DspReplayJob(input.Clone(), reader); }
            catch { reader.Dispose(); throw; }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or FormatException)
        { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
        string id = input.Job.AttemptId;
        if (!_active.TryAdd(id, job))
        {
            job.Dispose();
            throw new RpcException(new Status(StatusCode.AlreadyExists, "Attempt already running."));
        }
        return job;
    }

    internal ReplayJob Start(DspReplayStart input)
    {
        var job = Prepare(input);
        _ = ExecuteAsync(input.Job.AttemptId, job);
        return job.Snapshot();
    }

    internal ReplayBatchReply StartGroup(DspReplayGroupStart request)
    {
        var reply = new ReplayBatchReply();
        var prepared = new List<(DspReplayJob Job, string Id, ReplayBatchEntry Entry)>();
        for (int i = 0; i < request.Attempts.Count; i++)
        {
            var input = request.Attempts[i];
            var entry = new ReplayBatchEntry { Index = i };
            try
            {
                var job = Prepare(input);
                prepared.Add((job, input.Job.AttemptId, entry));
                reply.SessionId = input.Job.SessionId;
            }
            catch (RpcException error) { entry.Error = error.Status.Detail; }
            reply.Entries.Add(entry);
        }
        // All shared cursors are acquired before any worker can consume or release the source.
        foreach (var item in prepared)
        {
            _ = ExecuteAsync(item.Id, item.Job);
            item.Entry.Job = item.Job.Snapshot();
        }
        return reply;
    }

    private async Task ExecuteAsync(string id, DspReplayJob job)
    {
        try { await job.RunAsync(_shutdown.Token); }
        catch (Exception error) { Serilog.Log.Error(error, "Replay attempt {Id} failed", id); }
        finally
        {
            // A terminal status is durable before the active entry disappears.
            _active.TryRemove(id, out _);
            job.Dispose();
        }
    }

    internal DspReplayJob Get(string id) => _active.TryGetValue(id, out var job) ? job :
        throw new RpcException(new Status(StatusCode.NotFound, "Attempt is not active in DSP."));

    public void Dispose()
    {
        _shutdown.Cancel();
        _pool.Dispose();
    }
}

internal sealed class DspReplayJob : IDisposable
{
    private readonly DspReplayStart _input;
    private readonly ReplayRunControl _control;
    private readonly ReplayIdentity _identity;
    private readonly ReplayDecodeOptions _options;
    private readonly IReplayIqSource _reader;
    private ReplayDecodeOptions? _resolved;
    private long _consumed;
    private string _detail = "";
    private int _persisted;

    internal DspReplayJob(DspReplayStart input, IReplayIqSource reader)
    {
        _input = input;
        _reader = reader;
        var r = input.Request;
        var job = input.Job;
        DateTimeOffset? utc = string.IsNullOrWhiteSpace(r.RecordingStartUtc) ? null :
            DateTimeOffset.Parse(r.RecordingStartUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUniversalTime();
        _identity = new(Guid.Parse(job.SessionId), Guid.Parse(job.RecordingId), Guid.Parse(job.AttemptId),
            r.Profile.NoradId, utc);
        _options = new(r.OffsetHz, r.HasBandwidthHz ? r.BandwidthHz : null, r.Conjugate,
            r.FirstSample, r.HasEndSample ? r.EndSample : null, r.HasPreRollSeconds ? r.PreRollSeconds : 2,
            BlockSamples: r.Speed > 0 ? Math.Clamp(reader.Format.SampleRate / 100, 256, 4096) : 4096,
            FrequencyTrack: r.FrequencyTrack.Select(p => new ReplayFrequencyPoint(p.SampleIndex, p.OffsetHz)).ToArray(),
            AfcSearchHz: r.AfcSearchHz, AfcMinPeakDb: r.AfcMinPeakDb == 0 ? 8 : r.AfcMinPeakDb, AutoTune: r.AutoTune);
        _control = new ReplayRunControl(r.Speed);
        _consumed = job.FirstSample;
    }

    internal ReplayJob Snapshot(bool durableWrite = false)
    {
        var result = _input.Job.Clone();
        var state = _control.State;
        result.State = !durableWrite && Volatile.Read(ref _persisted) == 0 &&
            state is ReplayRunState.Completed or ReplayRunState.Cancelled or ReplayRunState.Failed
            ? ReplayRunState.Finalizing.ToString() : state.ToString();
        result.SamplesConsumed = Interlocked.Read(ref _consumed);
        if (_reader is IReplayReadMetrics metrics)
        {
            result.SourceReadSamples = metrics.SourceReadSamples;
            result.SharedCacheHitSamples = metrics.CacheHitSamples;
        }
        var resolved = Volatile.Read(ref _resolved);
        if (resolved is not null)
        {
            result.AppliedOffsetHz = resolved.OffsetHz;
            result.TuningBasis = resolved.AutoTuneReport?.Basis ?? (resolved.FrequencyTrack is { Count: > 0 } ? "frequency-trajectory" : "manual");
        }
        result.Detail = Volatile.Read(ref _detail);
        if (state == ReplayRunState.Ready && result.Detail.Length == 0 && (_options.AfcSearchHz > 0 || _options.AutoTune)) result.Detail = "Offline spectral AFC acquisition";
        result.UpdatedUtc = DateTimeOffset.UtcNow.ToString("O");
        return result;
    }

    internal ReplayJob Control(string operation)
    {
        _ = operation switch
        {
            "pause" => _control.Pause(),
            "resume" => _control.Resume(),
            "stop" => _control.Cancel(),
            _ => throw new RpcException(new Status(StatusCode.InvalidArgument, "Unknown replay control."))
        };
        return Snapshot();
    }

    internal async Task RunAsync(CancellationToken token)
    {
        try
        {

            var session = new TelemetryReplaySession(_input.Request.Profile, _identity);
            await session.RunArchivedAsync(_reader, _options, _control, _input.ArchiveRoot,
                new((position, _) => Interlocked.Exchange(ref _consumed, position),
                    resolved => { Volatile.Write(ref _resolved, resolved); Volatile.Write(ref _detail, ""); },
                    detail => Volatile.Write(ref _detail, detail)), token);
        }
        catch (Exception error)
        {
            Volatile.Write(ref _detail, error.Message);
            _control.Finish(token.IsCancellationRequested || _control.State is ReplayRunState.Cancelled or ReplayRunState.Cancelling
                ? ReplayRunState.Cancelled : ReplayRunState.Failed);
        }
        finally { Persist(); }
    }

    private void Persist()
    {
        string path = Path.Combine(_input.ArchiveRoot, "jobs", _input.Job.AttemptId + ".status.json");
        string part = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(part, JsonFormatter.Default.Format(Snapshot(durableWrite: true)));
            File.Move(part, path, true);
            Volatile.Write(ref _persisted, 1);
        }
        finally { File.Delete(part); }
    }

    public void Dispose()
    {
        _control.Dispose();
        _reader.Dispose();
    }
}
