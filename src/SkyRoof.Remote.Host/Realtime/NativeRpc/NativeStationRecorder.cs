using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeStationRecorder(StationDeviceBridge bridge) : StationRecorder.StationRecorderBase
{
    private StationRecorder.StationRecorderClient Client => new(bridge.NativeChannel);
    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<StationRecordingStatus> Start(StationRecordingStart request, ServerCallContext context)
    {
        using var call = Client.StartAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<StationRecordingStatus> Status(StationRecordingQuery request, ServerCallContext context)
    {
        using var call = Client.StatusAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<StationRecordingStatus> Stop(StationRecordingQuery request, ServerCallContext context)
    {
        using var call = Client.StopAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<StationRecordingListResult> ListFiles(StationRecordingListRequest request, ServerCallContext context)
    {
        using var call = Client.ListFilesAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override Task Download(StationRecordingFileRequest request, IServerStreamWriter<StationRecordingChunk> output, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, async token =>
        {
            using var call = Client.Download(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: token);
            while (await call.ResponseStream.MoveNext(token))
                await output.WriteAsync(call.ResponseStream.Current, token);
            return true;
        });

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<StationRecordingDeleteResult> DeleteFile(StationRecordingFileRequest request, ServerCallContext context)
    {
        using var call = Client.DeleteFileAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

}
