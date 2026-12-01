using Serilog;
using VE3NEA;

namespace SkyRoof;

internal sealed partial class PassRebuildCoordinator
{
    private CancellationTokenSource? groupPassCancellation;
    private long groupPassGeneration;
    private static readonly SemaphoreSlim GroupPassWorker = new(1, 1);
    private sealed record GroupPassCacheEntry(
      DateTime CachedUtc, SatnogsDbSatellite[] Sources,
      SatelliteTracker[] Trackers, SatellitePasses.FullRebuildSnapshot Snapshot);
    private readonly Dictionary<string, GroupPassCacheEntry> groupPassCache = new();
    private string? displayedPassGroupId;

    internal void CancelPendingGroupPassRebuild()
    {
      ++groupPassGeneration;
      groupPassCancellation?.Cancel();
      groupPassCancellation = null;
    }

    internal void QueueGroupPassRebuild(SatnogsDbSatellite[] source)
    {
      CancelPendingGroupPassRebuild();
      var tracks = source.Select(s => s.Tracker).ToArray();
      string groupId = ctx.Settings.Satellites.SelectedGroupId;
      var service = ctx.GroupPasses;
      if (groupPassCache.TryGetValue(groupId, out var entry) &&
          DateTime.UtcNow - entry.CachedUtc < TimeSpan.FromMinutes(2) &&
          entry.Sources.Length == source.Length &&
          source.Select((s, i) => ReferenceEquals(s, entry.Sources[i]) &&
            ReferenceEquals(tracks[i], entry.Trackers[i])).All(valid => valid))
      {
        service.ApplySelectedGroupSnapshot(entry.Snapshot);
        displayedPassGroupId = groupId;
        GroupPassesPublished?.Invoke(false);
        return;
      }

      // A full recomputation may take seconds on an Orekit/IKVM worker.
      // Clearing the SAME group's published list here makes the WinForms
      // virtual list empty at every cache expiry (the reported white flash).
      // Retain its last complete snapshot until the replacement is ready.
      // When switching to a different group, however, never show the old
      // group's satellites as if they belonged to the newly selected group.
      if (!CanRetainGroupPassesDuringRefresh(displayedPassGroupId, groupId))
      {
        service.ClearPendingGroupPasses();
        displayedPassGroupId = null;
      }
      var cancellation = new CancellationTokenSource();
      groupPassCancellation = cancellation;
      long generation = groupPassGeneration;
      ComputeGroupPassesAsync(service, groupId, source, tracks,
        generation, cancellation).DoNotAwait();
    }

    private async Task ComputeGroupPassesAsync(
      GroupSatellitePasses service, string groupId,
      SatnogsDbSatellite[] source, SatelliteTracker[] tracks,
      long generation, CancellationTokenSource cancellation)
    {
      try
      {
        var token = cancellation.Token;
        var snapshot = await Task.Run(async () =>
        {
          await GroupPassWorker.WaitAsync(token).ConfigureAwait(false);
          try { return service.ComputeFullRebuildSnapshot(source, token); }
          finally { GroupPassWorker.Release(); }
        }, token);
        if (token.IsCancellationRequested ||
            generation != groupPassGeneration ||
            !ReferenceEquals(service, ctx.GroupPasses) ||
            ctx.Settings.Satellites.SelectedGroupId != groupId)
          return;

        service.ApplySelectedGroupSnapshot(snapshot);
        displayedPassGroupId = groupId;
        groupPassCache[groupId] = new GroupPassCacheEntry(
          DateTime.UtcNow, source, tracks, snapshot);
        GroupPassesPublished?.Invoke(true);
      }
      catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
      catch (Exception ex)
      {
        Log.Error(ex, "Asynchronous Orekit group pass prediction failed.");
      }
      finally
      {
        if (ReferenceEquals(groupPassCancellation, cancellation))
          groupPassCancellation = null;
        cancellation.Dispose();
      }
    }

}
