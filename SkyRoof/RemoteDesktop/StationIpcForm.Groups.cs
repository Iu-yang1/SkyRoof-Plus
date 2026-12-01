using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private Task OpenGroupsAsync()
    {
        using var dialog = new StationGroupsDialog(client, ReadTrackingRequest, lifetime.Token,
            plan =>
            {
                draftSchedule.Passes.AddRange(plan.Passes);
                scheduleStatusLabel.Text = $"Draft: {draftSchedule.Passes.Count} passes";
            });
        dialog.ShowDialog(this);
        return Task.CompletedTask;
    }
}
