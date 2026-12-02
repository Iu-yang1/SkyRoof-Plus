namespace SkyRoof;

// Owns prediction generations and cache independently of WinForms.
// Callers serialize queue/cancel operations on their owning synchronization context.
internal sealed partial class PassRebuildCoordinator(StationRuntimeState ctx)
{
    internal event Action? HamPassesPublished;
    internal event Action<bool>? GroupPassesPublished;

    internal void InvalidateGroupCache()
    {
        CancelPendingGroupPassRebuild();
        groupPassCache.Clear();
    }

    internal void CancelAll()
    {
        CancelPendingHamPassRebuild();
        CancelPendingGroupPassRebuild();
    }

    internal static bool CanRetainGroupPassesDuringRefresh(
        string? displayedGroupId, string requestedGroupId) =>
        displayedGroupId == null ||
        string.Equals(displayedGroupId, requestedGroupId, StringComparison.Ordinal);
}
