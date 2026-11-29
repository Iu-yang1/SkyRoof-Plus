using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient
{
    private StationAutoQso.StationAutoQsoClient AutoQso => new(channel);

    public Task<AutoQsoStatus> StartAutoQsoJobAsync(AutoQsoStart request, CancellationToken token)
    {
        request = request.Clone();
        // Local pipe is a trusted local operator; WAN Host replaces the owner.
        request.Owner = "local-desktop";
        return AutoQso.StartAsync(request, deadline: DateTime.UtcNow.AddSeconds(20), cancellationToken: token).ResponseAsync;
    }

    public Task<AutoQsoStatus> ActiveAutoQsoJobAsync(CancellationToken token) =>
        AutoQso.ActiveAsync(new(), deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token).ResponseAsync;

    public Task<AutoQsoEvents> AutoQsoJobEventsAsync(string jobId, long after, CancellationToken token) =>
        AutoQso.EventsAsync(new AutoQsoQuery { JobId = jobId, AfterSequence = after },
            deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: token).ResponseAsync;

    public Task<AutoQsoStatus> StopAutoQsoJobAsync(string jobId, CancellationToken token) =>
        AutoQso.StopAsync(new AutoQsoQuery { JobId = jobId },
            deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token).ResponseAsync;
}
