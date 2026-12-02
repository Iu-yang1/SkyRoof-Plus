using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private TrackingRequest? plannedTracking;
    private readonly PassSchedulePlan draftSchedule = new();
    private readonly Label scheduleStatusLabel = new() { AutoSize = true };
    private readonly NumericUpDown schedulePriority = new() { Minimum = -1000, Maximum = 1000, Width = 65 };
    private readonly ComboBox scheduleRecord = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    private readonly ComboBox schedulePolicy = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly NumericUpDown elevationHysteresis = new() { DecimalPlaces = 1, Maximum = 180, Value = 2, Width = 65 };
    private readonly CheckBox scheduleResume = new() { Text = "Resume after restart", AutoSize = true };
    private readonly CheckBox schedulePreselect = new() { Text = "Preselect radio", AutoSize = true };
    private readonly CheckBox schedulePreposition = new() { Text = "Preposition 60 s", AutoSize = true };
    private string scheduleId = "";

    private void AddScheduleControls(FlowLayoutPanel toolbar)
    {
        scheduleRecord.Items.AddRange(["Off", "AF", "IQ"]);
        scheduleRecord.SelectedIndex = 0;
        schedulePolicy.Items.AddRange(["Finish current", "Priority", "Highest elevation"]);
        schedulePolicy.SelectedIndex = 0;
        toolbar.Controls.Add(Row("Priority", schedulePriority, scheduleRecord, schedulePolicy, "Hysteresis °", elevationHysteresis, scheduleResume,
            ActionButton("QUEUE PASS", QueuePassAsync), ActionButton("CLEAR QUEUE", ClearScheduleAsync), ActionButton("DRAFT TIMELINE", OpenTimelineAsync),
            ActionButton("START SCHEDULE", StartScheduleAsync), ActionButton("STOP SCHEDULE", StopScheduleAsync)));
        toolbar.Controls.Add(Row(schedulePreselect, schedulePreposition));
        toolbar.Controls.Add(scheduleStatusLabel);
    }

    private Task QueuePassAsync()
    {
        if (plannedTracking is null || passList.SelectedItems.Count != 1 ||
            passList.SelectedItems[0].Tag is not PassWindow pass)
            throw new InvalidOperationException("Plan and select a pass first.");
        var entry = new SkyRoof.Remote.Ipc.ScheduledPass
        {
            Id = Guid.NewGuid().ToString("N"), Label = plannedTracking.CatalogSatelliteId.Length > 0 ?
                plannedTracking.CatalogSatelliteId : plannedTracking.CelestialTarget,
            StartUtcMs = pass.AosUtcMilliseconds, EndUtcMs = pass.LosUtcMilliseconds,
            Priority = (int)schedulePriority.Value, RecordAudio = scheduleRecord.SelectedIndex == 1,
            RecordIq = scheduleRecord.SelectedIndex == 2, MaximumElevationDegrees = pass.MaximumElevationDegrees,
            Tracking = plannedTracking.Clone(), CulminationUtcMs = pass.CulminationUtcMilliseconds
        };
        entry.SkyPath.AddRange(pass.SkyPath);
        draftSchedule.Passes.Add(entry);
        scheduleStatusLabel.Text = $"Draft: {draftSchedule.Passes.Count} passes";
        return Task.CompletedTask;
    }

    private async Task OpenTimelineAsync()
    {
        var status = await client.GetScheduleAsync(lifetime.Token);
        using var dialog = new RemoteScheduleTimelineDialog(draftSchedule, status);
        dialog.ShowDialog(this);
        scheduleStatusLabel.Text = $"Draft: {draftSchedule.Passes.Count} passes";
    }

    private Task ClearScheduleAsync()
    {
        draftSchedule.Passes.Clear();
        scheduleStatusLabel.Text = "Draft cleared";
        return Task.CompletedTask;
    }

    private async Task StartScheduleAsync()
    {
        draftSchedule.FinishCurrent = schedulePolicy.SelectedIndex == 0;
        draftSchedule.HighestElevation = schedulePolicy.SelectedIndex == 2;
        draftSchedule.ElevationHysteresisDegrees = (double)elevationHysteresis.Value;
        draftSchedule.ResumeAfterRestart = scheduleResume.Checked;
        draftSchedule.PreselectRadio = schedulePreselect.Checked;
        draftSchedule.PrepositionRotator = schedulePreposition.Checked;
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
