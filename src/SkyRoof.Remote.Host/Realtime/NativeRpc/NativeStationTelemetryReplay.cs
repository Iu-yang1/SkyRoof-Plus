using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

[Authorize(Roles = "Operator,Administrator")]
public sealed class NativeStationTelemetryReplay(StationDeviceBridge bridge) : StationTelemetryReplay.StationTelemetryReplayBase
{
    private StationTelemetryReplay.StationTelemetryReplayClient Client => new(bridge.NativeChannel);

    public override Task<ReplayUploadReceipt> Upload(ReplayUpload request, ServerCallContext context) =>
        Client.UploadAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    public override Task<ReplayRecordingInfo> Inspect(ReplayInput request, ServerCallContext context) =>
        Client.InspectAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    public override Task<ReplayJob> Start(ReplayStart request, ServerCallContext context) =>
        Client.StartAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    public override Task<ReplayBatchReply> StartSegments(ReplayStart request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, token => Client.StartSegmentsAsync(request,
            deadline: NativeRpcContext.Deadline(context), cancellationToken: token).ResponseAsync);

    public override Task<ReplayBatchReply> StartBatch(ReplayBatchRequest request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, token => Client.StartBatchAsync(request,
            deadline: NativeRpcContext.Deadline(context), cancellationToken: token).ResponseAsync);

    public override Task<ReplayCompareReply> Compare(ReplayCompareRequest request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, token => Client.CompareAsync(request,
            deadline: NativeRpcContext.Deadline(context), cancellationToken: token).ResponseAsync);

    public override Task<ReplayJob> RecoverArica(ReplayAricaRecoveryRequest request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, token => Client.RecoverAricaAsync(request,
            deadline: NativeRpcContext.Deadline(context), cancellationToken: token).ResponseAsync);

    public override Task<ReplayJob> Status(ReplayJobKey request, ServerCallContext context) =>
        Client.StatusAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    public override Task<ReplayJob> Control(ReplayControl request, ServerCallContext context) =>
        Client.ControlAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    public override Task<ReplayPage> Results(ReplayPageRequest request, ServerCallContext context) =>
        Client.ResultsAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    public override Task<ReplayJobList> List(ReplayListRequest request, ServerCallContext context) =>
        Client.ListAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    public override Task<ReplaySpectrumReply> Spectrum(ReplayViewport request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, token => Client.SpectrumAsync(request,
            deadline: NativeRpcContext.Deadline(context), cancellationToken: token).ResponseAsync);

    public override Task<ReplayDerivedResult> Reparse(ReplayReparseRequest request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, token => Client.ReparseAsync(request,
            deadline: NativeRpcContext.Deadline(context), cancellationToken: token).ResponseAsync);

    public override Task<ReplayDerivedList> Derived(ReplayJobKey request, ServerCallContext context) =>
        Client.DerivedAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    public override Task<ReplayExportReply> ExportFrames(ReplayExportRequest request, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, token => Client.ExportFramesAsync(request,
            deadline: NativeRpcContext.Deadline(context), cancellationToken: token).ResponseAsync);

    public override Task Artifact(ReplayArtifactRequest request, IServerStreamWriter<ReplayArtifactChunk> response,
        ServerCallContext context) => NativeRpcContext.WithLeaseAsync(context, async token =>
        {
            using var call = Client.Artifact(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: token);
            while (await call.ResponseStream.MoveNext(token))
                await response.WriteAsync(call.ResponseStream.Current, token);
            return true;
        });
}
