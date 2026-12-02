using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed class StationGroupsDialog : RemoteLocalizedForm
{
    private readonly IStationClient client;
    private readonly Func<TrackingRequest> readTracking;
    private readonly CancellationToken token;
    private readonly Action<PassSchedulePlan> queue;
    private StationTargetGroups state = new();
    private StationTargetGroup draft = NewGroup();
    private readonly ComboBox groups = new() { Width = 230, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox name = new() { Width = 180 };
    private readonly TextBox targetName = new() { Width = 130 };
    private readonly NumericUpDown priority = new() { Minimum = -1000, Maximum = 1000, Width = 65 };
    private readonly NumericUpDown peak = new() { Maximum = 90, Width = 60 };
    private readonly ComboBox record = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    private readonly NumericUpDown hours = new() { Minimum = 1, Maximum = 72, Value = 24, Width = 60 };
    private readonly ListBox targets = new() { Width = 660, Height = 130 };
    private readonly ListBox timeline = new() { Width = 660, Height = 180 };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(660, 0) };
    private PassSchedulePlan? planned;
    private bool busy;
    private long draftRevision;

    internal StationGroupsDialog(IStationClient client, Func<TrackingRequest> readTracking, CancellationToken token, Action<PassSchedulePlan> queue)
    {
        this.client = client; this.readTracking = readTracking; this.token = token; this.queue = queue;
        Text = "Station satellite groups and UTC timeline";
        ClientSize = new Size(720, 580);
        record.Items.AddRange(["Off", "AF", "IQ"]);
        record.SelectedIndex = 0;
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        panel.Controls.Add(Row(groups, Button("LOAD", LoadAsync), Button("NEW", () => { SetDraft(NewGroup()); return Task.CompletedTask; }),
            Button("REFRESH", RefreshAsync)));
        panel.Controls.Add(Row("Group name", name, Button("SAVE", () => SaveAsync(false)), Button("DELETE", () => SaveAsync(true))));
        panel.Controls.Add(Row("Target", targetName, "Priority", priority, "Min peak", peak, record));
        panel.Controls.Add(Row(Button("ADD CURRENT TRACKING", AddAsync), Button("REMOVE TARGET", RemoveAsync)));
        panel.Controls.Add(targets);
        panel.Controls.Add(Row("Hours from now", hours, Button("PLAN GROUP", PlanAsync), Button("QUEUE TIMELINE", QueueAsync)));
        panel.Controls.Add(timeline);
        panel.Controls.Add(status);
        Controls.Add(panel);
        Shown += async (_, _) => await RunAsync(async () => { await RefreshAsync(); SetDraft(NewGroup()); });
    }

    private static StationTargetGroup NewGroup() => new() { Id = Guid.NewGuid().ToString("N") };
    private static FlowLayoutPanel Row(params object[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true };
        foreach (var item in controls) row.Controls.Add(item is Control c ? c : new Label { Text = item.ToString(), AutoSize = true });
        return row;
    }
    private Button Button(string text, Func<Task> action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += async (_, _) => await RunAsync(action);
        return button;
    }
    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        catch (Exception e) when (e is Grpc.Core.RpcException or InvalidOperationException or FormatException or ArgumentException or OperationCanceledException)
        { if (!IsDisposed) status.Text = e.Message; }
        finally { busy = false; }
    }
    private async Task RefreshAsync()
    {
        state = await client.ListGroupsAsync(token);
        groups.Items.Clear();
        foreach (var g in state.Groups) groups.Items.Add(g.Name);
        if (groups.Items.Count > 0) groups.SelectedIndex = 0;
        status.Text = "Station group revision " + state.Revision;
    }
    private Task LoadAsync()
    {
        if (groups.SelectedIndex >= 0) SetDraft(state.Groups[groups.SelectedIndex].Clone());
        return Task.CompletedTask;
    }
    private void SetDraft(StationTargetGroup group)
    {
        draft = group; draftRevision = state.Revision; name.Text = group.Name; planned = null; timeline.Items.Clear(); ShowTargets();
    }
    private void ShowTargets()
    {
        targets.Items.Clear();
        foreach (var t in draft.Targets) targets.Items.Add($"{t.Label} · priority {t.Priority} · min peak {t.MinimumPeakDegrees}° · REC {(t.RecordIq ? "IQ" : t.RecordAudio ? "AF" : "Off")}");
    }
    private Task AddAsync()
    {
        var request = readTracking();
        string label = targetName.Text.Trim();
        if (label.Length == 0) label = request.CelestialTarget.Length > 0 ? request.CelestialTarget : request.CatalogSatelliteId;
        if (label.Length == 0) throw new InvalidOperationException("Enter target label.");
        draft.Targets.Add(new StationTargetPreset { Id = Guid.NewGuid().ToString("N"), Label = label, Tracking = request,
            Priority = (int)priority.Value, MinimumPeakDegrees = (double)peak.Value, RecordAudio = record.SelectedIndex == 1, RecordIq = record.SelectedIndex == 2 });
        planned = null; timeline.Items.Clear(); ShowTargets();
        return Task.CompletedTask;
    }
    private Task RemoveAsync()
    {
        if (targets.SelectedIndex >= 0) draft.Targets.RemoveAt(targets.SelectedIndex);
        planned = null; timeline.Items.Clear(); ShowTargets();
        return Task.CompletedTask;
    }
    private async Task SaveAsync(bool delete)
    {
        draft.Name = name.Text.Trim();
        state = await client.SaveGroupAsync(new StationGroupMutation { ExpectedRevision = draftRevision, Group = draft, Delete = delete }, token);
        draftRevision = state.Revision;
        await RefreshAsync();
        if (delete) SetDraft(NewGroup());
    }
    private async Task PlanAsync()
    {
        await SaveAsync(false);
        long start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        planned = await client.PlanGroupAsync(new StationGroupSearch { GroupId = draft.Id, StartUtcMilliseconds = start,
            EndUtcMilliseconds = start + (long)hours.Value * 3600000, FinishCurrent = true }, token);
        timeline.Items.Clear();
        foreach (var p in planned.Passes) timeline.Items.Add($"{p.Label} · {DateTimeOffset.FromUnixTimeMilliseconds(p.StartUtcMs):MM-dd HH:mm:ss} – {DateTimeOffset.FromUnixTimeMilliseconds(p.EndUtcMs):HH:mm:ss} · {p.MaximumElevationDegrees:F1}°");
        status.Text = planned.Passes.Count + " windows";
    }
    private Task QueueAsync()
    {
        if (planned is null) throw new InvalidOperationException("Plan a group first.");
        queue(planned);
        Close();
        return Task.CompletedTask;
    }
}
