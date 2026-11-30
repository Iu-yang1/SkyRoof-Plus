using Grpc.Core;

namespace SkyRoof.Remote.Station;

// Opt-in schedule; manual and scheduled synchronization share the same gate.
internal sealed class WavelogSyncWorker(StationLogbookService logbook, ILogger<WavelogSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("SKYROOF_WAVELOG_SYNC_SECONDS"), out int seconds) || seconds <= 0)
            return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var result = await logbook.RunExternalAsync(stoppingToken);
                logger.LogInformation("Wavelog sync: pulled {Pulled}, matched {Matched}, pushed {Pushed}, more {More}",
                    result.Pulled, result.Matched, result.Pushed, result.HasMore);
            }
            catch (RpcException error) when (!stoppingToken.IsCancellationRequested)
            { logger.LogWarning("Wavelog synchronization failed: {Detail}", error.Status.Detail); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }
}
