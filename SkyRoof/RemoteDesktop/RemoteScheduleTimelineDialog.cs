using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed class RemoteScheduleTimelineDialog : RemoteLocalizedForm
{
    private readonly PassSchedulePlan draft;
    private readonly PassScheduleStatus snapshot;
    private readonly ListBox entries = new() { Dock = DockStyle.Left, Width = 265 };
    private readonly CheckBox stationView = new() { Text = "Station snapshot (read-only)", AutoSize = true };
    private readonly Button remove = new() { Text = "Remove selected", AutoSize = true };
    private readonly ScheduleTimelinePlot plot = new() { Dock = DockStyle.Fill };

    public RemoteScheduleTimelineDialog(PassSchedulePlan draft, PassScheduleStatus snapshot)
    {
        this.draft = draft;
        this.snapshot = snapshot;
        Text = "Pass schedule · UTC";
        Width = 1080;
        Height = 610;
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42 };
        toolbar.Controls.AddRange([stationView, remove, new Label
        { Text = "Wheel: zoom · drag: pan · select a pass in the list", AutoSize = true }]);
        Controls.Add(plot);
        Controls.Add(entries);
        Controls.Add(toolbar);
        stationView.CheckedChanged += (_, _) => Reload();
        entries.SelectedIndexChanged += (_, _) =>
        {
            plot.SelectedId = (entries.SelectedItem as ScheduleListItem)?.Pass.Id ?? "";
            plot.Invalidate();
        };
        remove.Click += (_, _) =>
        {
            if (stationView.Checked || entries.SelectedItem is not ScheduleListItem item) return;
            draft.Passes.Remove(item.Pass);
            Reload();
        };
        Reload();
    }

    private void Reload()
    {
        var passes = (stationView.Checked ? snapshot.Passes : draft.Passes).OrderBy(p => p.StartUtcMs).ToArray();
        entries.Items.Clear();
        entries.Items.AddRange(passes.Select(p => new ScheduleListItem(p)).Cast<object>().ToArray());
        plot.SetPasses(passes, stationView.Checked ? snapshot.ActivePassId : "",
            stationView.Checked ? snapshot.PreselectedPassId : "", stationView.Checked ? snapshot.PrepositionedPassId : "");
        remove.Enabled = !stationView.Checked;
    }

    private sealed record ScheduleListItem(SkyRoof.Remote.Ipc.ScheduledPass Pass)
    {
        public override string ToString() =>
            $"{DateTimeOffset.FromUnixTimeMilliseconds(Pass.StartUtcMs):MM-dd HH:mm}  {Pass.Label}";
    }
}
