using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient
{
    public Task<OfflineAfDecodeResult> DecodeOfflineAfAsync(OfflineAfDecodeRequest request, CancellationToken token) =>
        dsp.DecodeOfflineAfAsync(request, deadline: DateTime.UtcNow.AddMinutes(3), cancellationToken: token).ResponseAsync;
    public AsyncDuplexStreamingCall<OfflineQ65Slot, OfflineQ65SlotResult> DecodeOfflineQ65(CancellationToken token) =>
        dsp.DecodeOfflineQ65(cancellationToken: token);
}
