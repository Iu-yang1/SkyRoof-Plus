using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient
{
    private StationSdr.StationSdrClient Sdr => new(channel);

    public Task<SdrStatus> ReadSdrAsync(CancellationToken token) =>
        Sdr.ReadAsync(new(), deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;

    public Task<SdrStatus> StartSdrAsync(SdrCaptureRequest request, CancellationToken token) =>
        Sdr.StartAsync(request, deadline: DateTime.UtcNow.AddSeconds(20), cancellationToken: token).ResponseAsync;

    public Task<SdrStatus> StopSdrAsync(CancellationToken token) =>
        Sdr.StopAsync(new(), deadline: DateTime.UtcNow.AddSeconds(20), cancellationToken: token).ResponseAsync;
}
