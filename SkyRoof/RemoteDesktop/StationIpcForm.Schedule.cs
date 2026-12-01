using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private TrackingRequest? plannedTracking;
    private readonly PassSchedulePlan draftSchedule = new();
    private readonly Label scheduleStatusLabel = new() { AutoSize = true };
    private readonly NumericUpDown schedulePriority = new() { Minimum = -1000, Maximum = 1000, Width = 65 };
    private readonly CheckBox scheduleRecord = new() { Text = "Record AF", AutoSize = true };
    private readonly CheckBox scheduleFinish = new() { Text = "Finish current", AutoSize = true, Checked = true };
    private readonly CheckBox scheduleResume = new() { Text = "Resume after restart", AutoSize = true };
    private string scheduleId = "";

    private void AddScheduleControls(FlowLayoutPanel toolbar)
    {
        toolbar.Controls.Add(Row("Priority", schedulePriority, scheduleRecord, scheduleFinish, scheduleResume,
            ActionButton("QUEUE PASS", QueuePassAsync), ActionButton("CLEAR QUEUE", ClearScheduleAsync),
            ActionButton("START SCHEDULE", StartScheduleAsync), ActionButton("STOP SCHEDULE", StopScheduleAsync)));
        toolbar.Controls.Add(scheduleStatusLabel);
    }

    private Task QueuePassAsync()
    {
        if (plannedTracking is null || passList.SelectedItems.Count != 1 ||
            passList.SelectedItems[0].Tag is not PassWindow pass)
            throw new InvalidOperationException("Plan and select a pass first.");
        draftSchedule.Passes.Add(new SkyRoof.Remote.Ipc.ScheduledPass
        {
            Id = Guid.NewGuid().ToString("N"), Label = plannedTracking.CatalogSatelliteId.Length > 0 ?
                plannedTracking.CatalogSatelliteId : plannedTracking.CelestialTarget,
            StartUtcMs = pass.AosUtcMilliseconds, EndUtcMs = pass.LosUtcMilliseconds,
            Priority = (int)schedulePriority.Value, RecordAudio = scheduleRecord.Checked, Tracking = plannedTracking.Clone()
        });
        scheduleStatusLabel.Text = $"Draft: {draftSchedule.Passes.Count} passes";
        return Task.CompletedTask;
    }

    private Task ClearScheduleAsync()
    {
        draftSchedule.Passes.Clear();
        scheduleStatusLabel.Text = "Draft cleared";
        return Task.CompletedTask;
    }

    private async Task StartScheduleAsync()
    {
        draftSchedule.FinishCurrent = scheduleFinish.Checked;
        draftSchedule.ResumeAfterRestart = scheduleResume.Checked;
        ShowSchedule(await client.StartScheduleAsync(draftSchedule, lifetime.Token));
    }

    private async Task StopScheduleAsync() =>
        ShowSchedule(await client.StopScheduleAsync(scheduleId, lifetime.Token));

    private async Task RefreshScheduleAsync() => ShowSchedule(await client.GetScheduleAsync(lifetime.Token));

    private void ShowSchedule(PassScheduleStatus value)
    {
        if (IsDisposed) return;
        scheduleId = value.Id;
        scheduleStatusLabel.Text = $"Schedule {value.Phase} · {value.Passes.Count} passes · draft {draftSchedule.Passes.Count} · {value.Detail}";
    }
}
