using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal interface IOfflineReplayClient
{
    Task<ReplayUploadReceipt> UploadReplayAsync(ReplayUpload request, CancellationToken token);
    Task<ReplayRecordingInfo> InspectReplayAsync(ReplayInput request, CancellationToken token);
    Task<ReplayJob> StartReplayAsync(ReplayStart request, CancellationToken token);
    Task<ReplayBatchReply> StartReplaySegmentsAsync(ReplayStart request, CancellationToken token);
    Task<ReplayBatchReply> StartReplayBatchAsync(ReplayBatchRequest request, CancellationToken token);
    Task<ReplayCompareReply> CompareReplayAsync(ReplayCompareRequest request, CancellationToken token);
    Task<ReplayJob> RecoverAricaAsync(ReplayAricaRecoveryRequest request, CancellationToken token);
    Task<ReplayJob> ReplayStatusAsync(string attempt, CancellationToken token);
    Task<ReplayJob> ControlReplayAsync(ReplayControl request, CancellationToken token);
    Task<ReplayPage> ReplayResultsAsync(ReplayPageRequest request, CancellationToken token);
    Task<ReplayJobList> ListReplayJobsAsync(CancellationToken token);
    Task<ReplaySpectrumReply> ReplaySpectrumAsync(ReplayViewport request, CancellationToken token);
    Task CopyReplayArtifactAsync(ReplayArtifactRequest request, Stream output, CancellationToken token);
    Task<CatalogSearchResult> SearchCatalogAsync(string query, CancellationToken token);
    Task<StationRecordingListResult> ListStationRecordingsAsync(string cursor, CancellationToken token);
}

internal sealed partial class StationIpcClient : IOfflineReplayClient
{
    private StationTelemetryReplay.StationTelemetryReplayClient Replay => new(channel);

    public Task<ReplayUploadReceipt> UploadReplayAsync(ReplayUpload request, CancellationToken token) =>
        Replay.UploadAsync(request, cancellationToken: token).ResponseAsync;

    public Task<ReplayRecordingInfo> InspectReplayAsync(ReplayInput request, CancellationToken token) =>
        Replay.InspectAsync(request, cancellationToken: token).ResponseAsync;

    public Task<ReplayJob> StartReplayAsync(ReplayStart request, CancellationToken token) =>
        Replay.StartAsync(request, cancellationToken: token).ResponseAsync;

    public Task<ReplayBatchReply> StartReplaySegmentsAsync(ReplayStart request, CancellationToken token) =>
        Replay.StartSegmentsAsync(request, cancellationToken: token).ResponseAsync;

    public Task<ReplayBatchReply> StartReplayBatchAsync(ReplayBatchRequest request, CancellationToken token) =>
        Replay.StartBatchAsync(request, cancellationToken: token).ResponseAsync;

    public Task<ReplayCompareReply> CompareReplayAsync(ReplayCompareRequest request, CancellationToken token) =>
        Replay.CompareAsync(request, cancellationToken: token).ResponseAsync;

    public Task<ReplayJob> RecoverAricaAsync(ReplayAricaRecoveryRequest request, CancellationToken token) =>
        Replay.RecoverAricaAsync(request, cancellationToken: token).ResponseAsync;

    public Task<ReplayJob> ReplayStatusAsync(string attempt, CancellationToken token) =>
        Replay.StatusAsync(new ReplayJobKey { AttemptId = attempt }, cancellationToken: token).ResponseAsync;

    public Task<ReplayJob> ControlReplayAsync(ReplayControl request, CancellationToken token) =>
        Replay.ControlAsync(request, cancellationToken: token).ResponseAsync;

    public Task<ReplayPage> ReplayResultsAsync(ReplayPageRequest request, CancellationToken token) =>
        Replay.ResultsAsync(request, cancellationToken: token).ResponseAsync;

    public Task<ReplayJobList> ListReplayJobsAsync(CancellationToken token) =>
        Replay.ListAsync(new ReplayListRequest(), cancellationToken: token).ResponseAsync;

    public Task<ReplaySpectrumReply> ReplaySpectrumAsync(ReplayViewport request, CancellationToken token) =>
        Replay.SpectrumAsync(request, cancellationToken: token).ResponseAsync;

    public async Task CopyReplayArtifactAsync(ReplayArtifactRequest request, Stream output, CancellationToken token)
    {
        using var call = Replay.Artifact(request, cancellationToken: token);
        long offset = 0, total = -1;
        while (await call.ResponseStream.MoveNext(token))
        {
            var chunk = call.ResponseStream.Current;
            if (total < 0) total = chunk.TotalBytes;
            if (chunk.Offset != offset || chunk.TotalBytes != total || chunk.Data.Length > total - offset)
                throw new InvalidDataException("Inconsistent replay artifact stream.");
            await output.WriteAsync(chunk.Data.Memory, token);
            offset += chunk.Data.Length;
        }
        if (total >= 0 && offset != total) throw new EndOfStreamException("Incomplete replay artifact.");
    }
}
