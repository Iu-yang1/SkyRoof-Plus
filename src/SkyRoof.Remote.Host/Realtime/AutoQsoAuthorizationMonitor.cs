using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Host.Realtime;

// Detached jobs are owned by Station, not by a request or Host process.
// Reconcile token/role changes whenever the authenticated Host is available.
internal sealed class AutoQsoAuthorizationMonitor(StationDeviceBridge station,
    IServiceScopeFactory scopes, ILogger<AutoQsoAuthorizationMonitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var client = new StationAutoQso.StationAutoQsoClient(station.NativeChannel);
                var active = await client.ActiveAsync(new(), deadline: DateTime.UtcNow.AddSeconds(2),
                    cancellationToken: stoppingToken);
                if (!active.Running || !active.Detached || active.CredentialId.Length == 0) continue;
                await using var scope = scopes.CreateAsyncScope();
                if (!await AutoQsoIdentity.StillAuthorizedAsync(scope.ServiceProvider, active, stoppingToken))
                    await client.StopAsync(new AutoQsoQuery { JobId = active.JobId, Owner = active.Owner },
                        deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: stoppingToken);
            }
            catch (RpcException error) when (!stoppingToken.IsCancellationRequested)
            { logger.LogDebug(error, "Station automatic QSO authorization monitor will retry."); }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            { logger.LogWarning(error, "Unable to reconcile detached automatic QSO authorization."); }
        }
    }
}
