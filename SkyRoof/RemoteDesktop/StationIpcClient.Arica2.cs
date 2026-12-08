using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient
{
    private StationArica2.StationArica2Client Arica2 => new(channel);
    public Task<Arica2WorkspaceSnapshot> ReadArica2Async(Arica2ReadRequest request, CancellationToken token) =>
        Arica2.ReadAsync(request, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;
    public Task<Arica2WorkspaceSnapshot> ConfigureArica2Async(Arica2MissionConfiguration request, CancellationToken token) =>
        Arica2.ConfigureAsync(request, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;
    public Task<Arica2WorkspaceSnapshot> SendArica2Async(Arica2SendRequest request, CancellationToken token)
    {
        request.Principal = session;
        return Arica2.SendAsync(request, deadline: DateTime.UtcNow.AddSeconds(60), cancellationToken: token).ResponseAsync;
    }
    public Task<Arica2WorkspaceSnapshot> StopArica2Async(CancellationToken token) =>
        Arica2.StopAsync(new(), deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;
    public Task<Arica2WorkspaceSnapshot> NewArica2CaptureAsync(CancellationToken token) =>
        Arica2.NewCaptureAsync(new(), deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;
}
