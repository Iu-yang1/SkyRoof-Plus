using Google.Protobuf;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Orbit.Contracts;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed class StationTelemetryReplayService : StationTelemetryReplay.StationTelemetryReplayBase
{
    private readonly ReplayRecordingStore store;
    private readonly DspControlForwarder forwarder;
    private readonly IOrbitBackend orbit;

    public StationTelemetryReplayService(ReplayRecordingStore store, DspControlForwarder forwarder, IOrbitBackend orbit)
    {
        this.store = store;
        this.forwarder = forwarder;
        this.orbit = orbit;
    }

    private DspTelemetryReplay.DspTelemetryReplayClient Dsp => forwarder.ReplayClient;

    public override Task<ReplayUploadReceipt> Upload(ReplayUpload request, ServerCallContext context) =>
        TranslateAsync(() => store.UploadAsync(request, context.CancellationToken));

    public override Task<ReplayRecordingInfo> Inspect(ReplayInput request, ServerCallContext context) =>
        TranslateAsync(() => Task.FromResult(store.Inspect(request)));

    public override Task<ReplayJob> Start(ReplayStart request, ServerCallContext context) =>
        TranslateAsync(() => StartAsync(request, context.CancellationToken));

    private async Task<ReplayJob> StartAsync(ReplayStart request, CancellationToken token) =>
        await Dsp.StartAsync(ReplayAttemptFactory.Prepare(store, request, orbit), cancellationToken: token);

    public override Task<ReplayBatchReply> StartSegments(ReplayStart request, ServerCallContext context) =>
        TranslateAsync(() => StartGroupAsync(ReplaySegmentPlanner.Plan(store, request), context.CancellationToken));

    public override Task<ReplayBatchReply> StartBatch(ReplayBatchRequest request, ServerCallContext context) =>
        TranslateAsync(() => StartGroupAsync(request, context.CancellationToken));

    private Task<ReplayBatchReply> StartGroupAsync(ReplayBatchRequest request, CancellationToken token) =>
        ReplayBatchCoordinator.StartPreparedAsync(request, item => ReplayAttemptFactory.Prepare(store, item, orbit),
            async (group, ct) => await Dsp.StartGroupAsync(group, cancellationToken: ct), token);

    public override Task<ReplayCompareReply> Compare(ReplayCompareRequest request, ServerCallContext context) =>
        TranslateAsync(async () =>
        {
            var result = new ReplayCompareReply();
            foreach (string id in request.AttemptIds.Distinct(StringComparer.Ordinal))
            {
                var job = await StatusAsync(new ReplayJobKey { AttemptId = id }, context.CancellationToken);
                result.Comparisons.Add(ReplayComparisonReader.Read(store, job, context.CancellationToken));
            }
            return result;
        });

    public override Task<ReplayJob> RecoverArica(ReplayAricaRecoveryRequest request, ServerCallContext context) =>
        TranslateAsync(() => Task.Run(() => ReplayAricaRecovery.Recover(store, request, context.CancellationToken), context.CancellationToken));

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
        TranslateAsync(async () =>
        {
            var paths = store.ResolveSources(request.Input);
            var viewport = new DspReplayViewport { Viewport = request, SourcePath = paths[0] };
            viewport.SourcePaths.AddRange(paths);
            return await Dsp.SpectrumAsync(viewport, cancellationToken: context.CancellationToken);
        });

    public override Task<ReplayDerivedResult> Reparse(ReplayReparseRequest request, ServerCallContext context) =>
        TranslateAsync(async () =>
        {
            var job = await StatusAsync(new ReplayJobKey { AttemptId = request.AttemptId }, context.CancellationToken);
            if (!IsTerminal(job.State))
                throw new RpcException(new Status(StatusCode.FailedPrecondition, "Complete or stop the selected attempt before reparsing."));
            return await Dsp.ReparseAsync(new DspReplayReparseRequest
            {
                ArchiveDirectory = store.ArchivePath(request.AttemptId), DefinitionJson = request.DefinitionJson
            }, cancellationToken: context.CancellationToken);
        });

    public override Task<ReplayDerivedList> Derived(ReplayJobKey request, ServerCallContext context) =>
        TranslateAsync(() =>
        {
            string folder = store.ArchivePath(request.AttemptId);
            var result = new ReplayDerivedList();
            if (Directory.Exists(folder))
                result.Names.AddRange(Directory.EnumerateFiles(folder, "reparsed-*.jsonl")
                    .Select(path => Path.GetFileName(path)).Where(ReplayRecordingStore.IsDerivedName).OrderBy(name => name, StringComparer.Ordinal));
            return Task.FromResult(result);
        });

    public override Task<ReplayExportReply> ExportFrames(ReplayExportRequest request, ServerCallContext context) =>
        TranslateAsync(async () =>
        {
            var job = await StatusAsync(new ReplayJobKey { AttemptId = request.AttemptId }, context.CancellationToken);
            if (!IsTerminal(job.State)) throw new RpcException(new Status(StatusCode.FailedPrecondition, "Complete or stop the attempt before exporting."));
            string folder = store.ArchivePath(request.AttemptId);
            string stream = request.Stream.Length > 0 ? request.Stream : request.Format == "csv" ? "frames" : "raw-frames";
            string source = stream switch { "frames" => "frames.jsonl", "raw-frames" => "raw-frames.jsonl", _ when ReplayRecordingStore.IsDerivedName(stream) => stream, _ => throw new ArgumentException("Invalid frame stream.") };
            if (source == "raw-frames.jsonl" && !File.Exists(Path.Combine(folder, source))) source = "frames.jsonl";
            string name = "export-" + Guid.NewGuid().ToString("N") + ReplayFrameExport.Extension(request.Format);
            var count = await ReplayFrameExport.RunAsync(Path.Combine(folder, source), Path.Combine(folder, name), request.Format, context.CancellationToken);
            return new ReplayExportReply { Name = name, Written = count.Written, Skipped = count.Skipped };
        });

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
