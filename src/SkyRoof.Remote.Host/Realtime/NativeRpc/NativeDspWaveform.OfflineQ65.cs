using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

public sealed partial class NativeDspWaveform
{
    [Authorize(Roles = "Operator,Administrator")]
    public override Task<NativeDigitalRxConfiguration> ConfigureNativeDigital(NativeDigitalRxConfiguration request, ServerCallContext context) =>
        Client.ConfigureNativeDigitalAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

    [Authorize(Roles = "Operator,Administrator")]
    public override Task<NativeDigitalWaveform> EncodeNativeDigital(NativeDigitalEncodeRequest request, ServerCallContext context) =>
        Client.EncodeNativeDigitalAsync(request, deadline: NativeRpcContext.Deadline(context), cancellationToken: context.CancellationToken).ResponseAsync;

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
