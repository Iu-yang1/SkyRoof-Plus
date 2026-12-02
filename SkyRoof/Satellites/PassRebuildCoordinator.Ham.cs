using Serilog;
using VE3NEA;

namespace SkyRoof;

internal sealed partial class PassRebuildCoordinator
{
    private long hamPassGeneration;
    private CancellationTokenSource? hamPassCancellation;
    private static readonly SemaphoreSlim HamPassWorker = new(1, 1);

    internal void CancelPendingHamPassRebuild()
    {
      ++hamPassGeneration;
      hamPassCancellation?.Cancel();
      hamPassCancellation = null;
    }

    internal void QueueHamPassRebuild()
    {
      CancelPendingHamPassRebuild();
      var service = ctx.HamPasses;
      var selected = ctx.SatnogsDb.Satellites
        .Where(s => s.Flags.HasFlag(SatelliteFlags.Vhf) ||
                    s.Flags.HasFlag(SatelliteFlags.Uhf))
        .ToArray();
      var cancellation = new CancellationTokenSource();
      hamPassCancellation = cancellation;
      long generation = hamPassGeneration;
      RebuildHamPassesAsync(service, selected, generation, cancellation).DoNotAwait();
    }

    private async Task RebuildHamPassesAsync(
      HamSatellitePasses service, SatnogsDbSatellite[] selected,
      long generation, CancellationTokenSource cancellation)
    {
      try
      {
        var token = cancellation.Token;
        var snapshot = await Task.Run(async () =>
        {
          await HamPassWorker.WaitAsync(token).ConfigureAwait(false);
          try { return service.ComputeFullRebuildSnapshot(selected, token); }
          finally { HamPassWorker.Release(); }
        }, token);

        if (token.IsCancellationRequested ||
            generation != hamPassGeneration ||
            !ReferenceEquals(service, ctx.HamPasses))
          return;

        service.ApplyFullRebuildSnapshot(snapshot);
        HamPassesPublished?.Invoke();
      }
      catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
      catch (Exception ex)
      {
        Log.Error(ex, "Background amateur satellite pass rebuild failed.");
      }
      finally
      {
        if (ReferenceEquals(hamPassCancellation, cancellation))
          hamPassCancellation = null;
        cancellation.Dispose();
      }
    }

}
