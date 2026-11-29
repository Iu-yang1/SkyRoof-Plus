using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed class NativeDspWaveform(StationDeviceBridge bridge) : DspWaveform.DspWaveformBase
{
    private DspWaveform.DspWaveformClient Client => new(bridge.NativeChannel);
    [Authorize(Roles = "Operator,Administrator")]
    public override Task<TelemetryIqReceipt> PublishTelemetryIq(IAsyncStreamReader<TelemetryIqBlock> input, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, async token =>
        {
            using var call = Client.PublishTelemetryIq(deadline: NativeRpcContext.Deadline(context), cancellationToken: token);
            while (await input.MoveNext(token))
                await call.RequestStream.WriteAsync(input.Current, token);
            await call.RequestStream.CompleteAsync();
            return await call.ResponseAsync;
        });

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<TelemetryRxConfiguration> ConfigureTelemetry(TelemetryRxConfiguration request, ServerCallContext context)
    {
        using var call = Client.ConfigureTelemetryAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<Q65EncodedWaveform> EncodeQ65(Q65EncodeRequest request, ServerCallContext context)
    {
        using var call = Client.EncodeQ65Async(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<Q65RxConfiguration> ConfigureQ65(Q65RxConfiguration request, ServerCallContext context)
    {
        using var call = Client.ConfigureQ65Async(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    public override async Task<CwHistoryReply> GetCwHistory(CwHistoryRequest request, ServerCallContext context)
    {
        using var call = Client.GetCwHistoryAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<CwRxConfiguration> ConfigureCw(CwRxConfiguration request, ServerCallContext context)
    {
        using var call = Client.ConfigureCwAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<EncodedWaveform> EncodeFt4(Ft4EncodeRequest request, ServerCallContext context)
    {
        using var call = Client.EncodeFt4Async(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override async Task<OfflineAfDecodeResult> DecodeOfflineAf(OfflineAfDecodeRequest request, ServerCallContext context)
    {
        using var call = Client.DecodeOfflineAfAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken);
        var result = await call.ResponseAsync;
        return result;
    }

    [Authorize(Roles = "Operator,Administrator")]
    public override Task DecodeOfflineQ65(IAsyncStreamReader<OfflineQ65Slot> input,
        IServerStreamWriter<OfflineQ65SlotResult> output, ServerCallContext context) =>
        NativeRpcContext.WithLeaseAsync(context, async token =>
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var call = Client.DecodeOfflineQ65(deadline: NativeRpcContext.Deadline(context), cancellationToken: cancellation.Token);
            var upload = UploadAsync();
            try
            {
                while (await call.ResponseStream.MoveNext(cancellation.Token))
                    await output.WriteAsync(call.ResponseStream.Current, cancellation.Token);
                await upload;
                return true;
            }
            finally { await cancellation.CancelAsync(); }
            async Task UploadAsync()
            {
                while (await input.MoveNext(cancellation.Token))
                    await call.RequestStream.WriteAsync(input.Current, cancellation.Token);
                await call.RequestStream.CompleteAsync();
            }
        });
}
