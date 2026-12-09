using System.Globalization;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed class StationTelemetryReplayService : StationTelemetryReplay.StationTelemetryReplayBase
{
    private readonly ReplayRecordingStore store;
    private readonly DspControlForwarder forwarder;

    public StationTelemetryReplayService(ReplayRecordingStore store, DspControlForwarder forwarder)
    {
        this.store = store;
        this.forwarder = forwarder;
    }

    private DspTelemetryReplay.DspTelemetryReplayClient Dsp => forwarder.ReplayClient;

    public override Task<ReplayUploadReceipt> Upload(ReplayUpload request, ServerCallContext context) =>
        TranslateAsync(() => store.UploadAsync(request, context.CancellationToken));

    public override Task<ReplayRecordingInfo> Inspect(ReplayInput request, ServerCallContext context) =>
        TranslateAsync(() => Task.FromResult(store.Inspect(request)));

    public override Task<ReplayJob> Start(ReplayStart request, ServerCallContext context) =>
        TranslateAsync(() => StartAsync(request, context.CancellationToken));

    private async Task<ReplayJob> StartAsync(ReplayStart request, CancellationToken token)
    {
        var r = request.Clone();
        if (r.Input is null || r.Profile is null) throw new ArgumentException("Recording and protocol profile are required.");
        if (r.Input.StationRecording.Length > 0 && r.Input.RecordingId.Length == 0)
            r.Input.RecordingId = Guid.NewGuid().ToString("N");
        r.Input.RecordingId = ReplayRecordingStore.Id(r.Input.RecordingId);
        var info = store.Inspect(r.Input);
        Validate(r, info.SampleCount);
        string now = DateTimeOffset.UtcNow.ToString("O");
        var job = new ReplayJob
        {
            AttemptId = Guid.NewGuid().ToString("N"),
            SessionId = r.SessionId.Length == 0 ? Guid.NewGuid().ToString("N") : ReplayRecordingStore.Id(r.SessionId),
            RecordingId = r.Input.RecordingId, Satellite = r.Profile.Satellite,
            State = "Ready", StartedUtc = now, UpdatedUtc = now, FirstSample = r.FirstSample,
            SamplesConsumed = r.FirstSample, SampleRate = info.SampleRate,
            EndSample = r.HasEndSample ? r.EndSample : info.SampleCount
        };
        r.SessionId = job.SessionId;
        r.Profile.Input = "iq-cf32";
        r.Profile.KissPort = 0;
        r.Profile.UploadSatnogs = false;
        store.CreateAttempt(job, r);
        // The private call carries the station-resolved path, not a client-controlled path.
        return await Dsp.StartAsync(new DspReplayStart
        {
            Request = r, Job = job, SourcePath = store.Resolve(r.Input), ArchiveRoot = store.Root
        }, cancellationToken: token);
    }

    private static void Validate(ReplayStart r, long samples)
    {
        if (r.Profile.NoradId <= 0 || r.FirstSample < 0 || r.FirstSample >= samples ||
            (r.HasEndSample && (r.EndSample <= r.FirstSample || r.EndSample > samples)) ||
            !double.IsFinite(r.OffsetHz) || !double.IsFinite(r.Speed) || r.Speed < 0 ||
            (r.HasBandwidthHz && (!double.IsFinite(r.BandwidthHz) || r.BandwidthHz <= 0)))
            throw new ArgumentException("Invalid replay range, profile or tuning.");
        if (r.RecordingStartUtc.Length > 0 &&
            !DateTimeOffset.TryParse(r.RecordingStartUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))
            throw new ArgumentException("Invalid recording start UTC.");
    }

    public override Task<ReplayJob> Status(ReplayJobKey request, ServerCallContext context) =>
        TranslateAsync(() => StatusAsync(request, context.CancellationToken));

    private async Task<ReplayJob> StatusAsync(ReplayJobKey request, CancellationToken token)
    {
        var persisted = store.Status(request.AttemptId);
        if (IsTerminal(persisted.State)) return persisted;
        try { return await Dsp.StatusAsync(request, cancellationToken: token); }
        catch (RpcException error) when (error.StatusCode == StatusCode.NotFound)
        {
            persisted = store.Status(request.AttemptId);
            if (!IsTerminal(persisted.State))
            {
                persisted.State = "Interrupted";
                persisted.Detail = "No matching active DSP attempt.";
            }
            return persisted;
        }
    }

    private static bool IsTerminal(string state) => state is "Completed" or "Failed" or "Cancelled" or "Interrupted";

    public override Task<ReplayJob> Control(ReplayControl request, ServerCallContext context) =>
        TranslateAsync(async () =>
        {
            var job = store.Status(request.AttemptId);
            if (IsTerminal(job.State)) return job;
            try { return await Dsp.ControlAsync(request, cancellationToken: context.CancellationToken); }
            catch (RpcException error) when (error.StatusCode == StatusCode.NotFound)
            { return await StatusAsync(new ReplayJobKey { AttemptId = request.AttemptId }, context.CancellationToken); }
        });

    public override Task<ReplayPage> Results(ReplayPageRequest request, ServerCallContext context) =>
        TranslateAsync(() => Task.FromResult(store.Results(request)));

    public override Task<ReplayJobList> List(ReplayListRequest request, ServerCallContext context) =>
        TranslateAsync(() => Task.FromResult(store.List()));

    public override Task<ReplaySpectrumReply> Spectrum(ReplayViewport request, ServerCallContext context) =>
        TranslateAsync(async () => await Dsp.SpectrumAsync(new DspReplayViewport
        {
            Viewport = request, SourcePath = store.Resolve(request.Input)
        }, cancellationToken: context.CancellationToken));

    public override async Task Artifact(ReplayArtifactRequest request, IServerStreamWriter<ReplayArtifactChunk> response,
        ServerCallContext context)
    {
        using var stream = new FileStream(store.ArtifactPath(request), FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        long length = stream.Length;
        byte[] buffer = new byte[262144];
        while (stream.Position < length)
        {
            long offset = stream.Position;
            int count = (int)Math.Min(buffer.Length, length - offset);
            await stream.ReadExactlyAsync(buffer.AsMemory(0, count), context.CancellationToken);
            await response.WriteAsync(new ReplayArtifactChunk
            {
                Offset = offset, TotalBytes = length, Data = ByteString.CopyFrom(buffer, 0, count)
            }, context.CancellationToken);
        }
    }

    private static async Task<T> TranslateAsync<T>(Func<Task<T>> operation)
    {
        try { return await operation(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
    }
}
