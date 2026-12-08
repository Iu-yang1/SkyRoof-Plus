using Grpc.Core;
using SkyRoof.Remote.Ipc;
using System.Globalization;

namespace SkyRoof.RemoteDesktop;

internal sealed class RemoteArica2Workspace : UserControl
{
    private readonly IStationClient client;
    private readonly CancellationTokenSource lifetime = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly PictureBox image = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = SystemColors.ControlDarkDark };
    private readonly ComboBox candidates = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ListBox groups = new() { Dock = DockStyle.Fill };
    private readonly Label coverage = new() { Dock = DockStyle.Top, Height = 42 };
    private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 32, AutoEllipsis = true };
    private readonly ListView slots = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false };
    private readonly TextBox message = new() { Width = 110, MaxLength = 8 };
    private readonly TextBox log = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox callsign = new() { Width = 100, MaxLength = 6, CharacterCasing = CharacterCasing.Upper };
    private readonly ComboBox mission = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    private readonly DateTimePicker start = DatePicker(), end = DatePicker();
    private readonly NumericUpDown bt = new() { DecimalPlaces = 2, Minimum = 0.01m, Maximum = 10, Increment = 0.1m, Value = 0.5m };
    private readonly NumericUpDown amplitude = new() { DecimalPlaces = 2, Minimum = 0.01m, Maximum = 1, Increment = 0.05m, Value = 0.5m };
    private readonly NumericUpDown flags = new() { Minimum = 1, Maximum = 9000, Value = 32 };
    private readonly NumericUpDown tail = new() { Minimum = 1, Maximum = 9000, Value = 4 };
    private readonly CheckBox externalKiss = new() { Text = "External TNC (modem PTT/VOX off)", AutoSize = true };
    private readonly CheckBox autoWindow = new() { Text = "Wait for CW beacon (experimental)", AutoSize = true };
    private readonly CheckBox invert = new() { Text = "Invert", AutoSize = true };
    private readonly List<Button> sendButtons = new();
    private Arica2WorkspaceSnapshot? snapshot;
    private DateTimeOffset windowEnd;
    private bool polling, busy, configured, disposing;

    private static string L(string en, string zh) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? zh : en;
    private static DateTimePicker DatePicker() => new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd HH:mm:ss", Width = 170, Value = DateTime.UtcNow };
    private static FlowLayoutPanel Row(params Control[] children)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        row.Controls.AddRange(children);
        return row;
    }
    private static Label LabelFor(string text) => new() { Text = text, AutoSize = true, Padding = new Padding(0, 7, 0, 0) };

    internal RemoteArica2Workspace(IStationClient client)
    {
        this.client = client;
        Dock = DockStyle.Fill;
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var images = new TabPage(L("Images", "图像接收"));
        var messages = new TabPage(L("Messages", "消息交换"));
        var communications = new TabPage(L("Communications", "通信记录"));
        var settings = new TabPage(L("Settings", "设置"));
        tabs.TabPages.AddRange(new[] { images, messages, communications, settings });

        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        split.Controls.Add(image, 0, 0);
        var side = new Panel { Dock = DockStyle.Fill };
        side.Controls.Add(groups); side.Controls.Add(coverage); side.Controls.Add(candidates);
        split.Controls.Add(side, 1, 0);
        images.Controls.Add(split);
        images.Controls.Add(Row(
            ButtonFor(L("Recommend", "推荐分包组"), () => { if (snapshot?.HasRecommendedGroup == true) groups.SelectedIndex = snapshot.RecommendedGroup; return Task.CompletedTask; }),
            SendButton(L("Request group", "请求所选组"), "image"),
            ButtonFor(L("Save JPEG", "保存图像"), SaveImageAsync),
            ButtonFor(L("New capture", "新建会话"), async () => ShowSnapshot(await client.NewArica2CaptureAsync(lifetime.Token)))));

        slots.Columns.Add("ID", 45); slots.Columns.Add("Callsign", 100); slots.Columns.Add(L("Message", "消息"), 130); slots.Columns.Add(L("State", "状态"), 100);
        messages.Controls.Add(slots);
        messages.Controls.Add(Row(LabelFor(L("Message (8 ASCII bytes)", "消息（8 ASCII 字节）")), message,
            SendButton(L("Upload", "上传"), "upload"), SendButton("Parrot", "parrot"),
            SendButton(L("Confirm slots", "刷新列表"), "confirm"), SendButton(L("Read slot", "读取选中槽"), "download")));
        communications.Controls.Add(log);
        mission.Items.AddRange(new object[] { "image", "message" });
        mission.SelectedIndex = 0;
        var options = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        options.Controls.Add(Row(LabelFor("Callsign"), callsign, LabelFor(L("Mission", "任务")), mission));
        options.Controls.Add(Row(LabelFor(L("Published start UTC", "公告开始 UTC")), start));
        options.Controls.Add(Row(LabelFor(L("Published end UTC", "公告结束 UTC")), end));
        options.Controls.Add(Row(LabelFor("BT"), bt, LabelFor("AF amplitude"), amplitude, LabelFor("TX flags"), flags, LabelFor("Tail"), tail, invert));
        options.Controls.Add(Row(externalKiss));
        options.Controls.Add(Row(ButtonFor(L("Save configuration", "保存设置"), SaveConfigAsync)));
        settings.Controls.Add(options);
        Controls.Add(tabs);
        Controls.Add(Row(autoWindow, ButtonFor(L("CW ended / mark RX window", "CW 结束 / 标记接收窗口"), () =>
        {
            windowEnd = DateTimeOffset.UtcNow.AddSeconds(15);
            UpdateButtons();
            return Task.CompletedTask;
        }), ButtonFor(L("Arm one local KISS request", "允许一次本地 KISS 请求"), () => SendAsync("arm-kiss")), ButtonFor("STOP TX", async () => { windowEnd = default; ShowSnapshot(await client.StopArica2Async(lifetime.Token)); })));
        Controls.Add(status);
        candidates.Format += (_, e) => { if (e.ListItem is int id) e.Value = $"0x{id:X2}"; };
        candidates.FormattingEnabled = true;
        timer.Tick += async (_, _) => await RefreshAsync();
        VisibleChanged += (_, _) => timer.Enabled = IsHandleCreated && Visible && !disposing;
        // Start polling only when a displayed workspace has a window handle.
        HandleCreated += (_, _) => timer.Enabled = Visible && !disposing;
        HandleDestroyed += (_, _) => timer.Stop();
        UpdateButtons();
    }

    private Button ButtonFor(string text, Func<Task> action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception error) when (error is RpcException or IOException or InvalidOperationException or ArgumentException or OperationCanceledException)
            { if (!disposing) status.Text = error.Message; }
        };
        return button;
    }

    private Button SendButton(string title, string operation)
    {
        var button = ButtonFor(title, () => SendAsync(operation));
        button.Tag = operation;
        sendButtons.Add(button);
        return button;
    }

    private async Task SendAsync(string operation)
    {
        if (busy) return;
        busy = true; UpdateButtons();
        try
        {
            var request = new Arica2SendRequest { Operation = operation,
                GroupIndex = Math.Max(0, groups.SelectedIndex), Slot = slots.SelectedItems.Count == 0 ? 1 : int.Parse(slots.SelectedItems[0].Text),
                Message = message.Text, ConfirmedWindowEndUtcMs = autoWindow.Checked && operation != "arm-kiss" ? 0 : windowEnd.ToUnixTimeMilliseconds() };
            ShowSnapshot(await client.SendArica2Async(request, lifetime.Token));
        }
        finally { busy = false; if (!disposing) UpdateButtons(); }
    }

    private async Task SaveConfigAsync()
    {
        var config = new Arica2MissionConfiguration { Callsign = callsign.Text, Mission = mission.SelectedItem?.ToString() ?? "image",
            StartUtcMs = new DateTimeOffset(DateTime.SpecifyKind(start.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
            EndUtcMs = new DateTimeOffset(DateTime.SpecifyKind(end.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
            Bt = (double)bt.Value, Amplitude = (float)amplitude.Value, PreambleFlags = (int)flags.Value,
            TailFlags = (int)tail.Value, Invert = invert.Checked, ExternalKiss = externalKiss.Checked };
        configured = true;
        ShowSnapshot(await client.ConfigureArica2Async(config, lifetime.Token));
    }

    private Task SaveImageAsync()
    {
        if (snapshot?.Jpeg.IsEmpty != false) return Task.CompletedTask;
        byte[] bytes = snapshot.Jpeg.ToByteArray();
        using var dialog = new SaveFileDialog { Filter = "JPEG|*.jpg", FileName = "ARICA-2-candidate.jpg" };
        if (dialog.ShowDialog(this) == DialogResult.OK) File.WriteAllBytes(dialog.FileName, bytes);
        return Task.CompletedTask;
    }

    private async Task RefreshAsync()
    {
        if (polling || disposing) return;
        polling = true;
        try
        {
            var request = new Arica2ReadRequest();
            if (candidates.SelectedItem is int selected) request.CommandId = selected;
            ShowSnapshot(await client.ReadArica2Async(request, lifetime.Token));
        }
        catch (Exception error) when (error is RpcException or IOException or OperationCanceledException)
        { if (!disposing) status.Text = error.Message; }
        finally { polling = false; if (!disposing) UpdateButtons(); }
    }

    private void ShowSnapshot(Arica2WorkspaceSnapshot next)
    {
        if (disposing) return;
        var old = snapshot;
        snapshot = next;
        if (!configured)
        {
            configured = true;
            var c = next.Configuration;
            callsign.Text = c.Callsign; mission.SelectedItem = c.Mission;
            if (c.StartUtcMs > 0) start.Value = DateTimeOffset.FromUnixTimeMilliseconds(c.StartUtcMs).UtcDateTime;
            if (c.EndUtcMs > 0) end.Value = DateTimeOffset.FromUnixTimeMilliseconds(c.EndUtcMs).UtcDateTime;
            bt.Value = Math.Clamp((decimal)c.Bt, bt.Minimum, bt.Maximum);
            amplitude.Value = Math.Clamp((decimal)c.Amplitude, amplitude.Minimum, amplitude.Maximum);
            flags.Value = Math.Clamp(c.PreambleFlags, (int)flags.Minimum, (int)flags.Maximum);
            tail.Value = Math.Clamp(c.TailFlags, (int)tail.Minimum, (int)tail.Maximum);
            invert.Checked = c.Invert;
            externalKiss.Checked = c.ExternalKiss;
        }
        if (!candidates.Items.Cast<int>().SequenceEqual(next.CommandIds))
        {
            candidates.Items.Clear(); candidates.Items.AddRange(next.CommandIds.Cast<object>().ToArray());
            if (next.HasSelectedCommandId) candidates.SelectedItem = next.SelectedCommandId;
        }
        int selectedGroup = groups.SelectedIndex;
        groups.BeginUpdate(); groups.Items.Clear();
        foreach (var g in next.Groups) groups.Items.Add($"{g.First:D3}–{g.Last:D3}   {g.Received}/25");
        if (groups.Items.Count > 0) groups.SelectedIndex = Math.Clamp(selectedGroup, 0, groups.Items.Count - 1);
        groups.EndUpdate();
        coverage.Text = $"{next.ReceivedPackets}/325 · {next.ImageState}\r\nRST {next.RecoveredIntervals}/120 · {L("Conflicts", "冲突")} {next.Conflicts} · ID {string.Join(",", next.AssociatedCommandIds.Select(id => id.ToString("X2")))}";
        if (old == null || !old.Jpeg.Equals(next.Jpeg))
        {
            Bitmap? bitmap = null;
            if (!next.Jpeg.IsEmpty)
            {
                try { using var stream = new MemoryStream(next.Jpeg.ToByteArray()); using var decoded = Image.FromStream(stream, false, true); bitmap = new Bitmap(decoded); }
                catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.ExternalException)
                { Serilog.Log.Warning(error, "ARICA-2 remote JPEG decode failed"); }
            }
            var previous = image.Image; image.Image = bitmap; previous?.Dispose();
        }
        string? selectedSlot = slots.SelectedItems.Count == 0 ? null : slots.SelectedItems[0].Text;
        slots.BeginUpdate(); slots.Items.Clear();
        foreach (var s in next.Slots)
        {
            var row = new ListViewItem(new[] { s.Id.ToString(), s.Callsign, s.Message, s.State });
            slots.Items.Add(row); row.Selected = row.Text == selectedSlot;
        }
        slots.EndUpdate();
        string text = string.Join(Environment.NewLine, next.Events);
        if (log.Text != text) { log.Text = text; log.SelectionStart = log.TextLength; log.ScrollToCaret(); }
        status.Text = next.TxState + " · " + next.Detail;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool idle = !busy && snapshot?.TxState is not ("Transmitting" or "AwaitingResponse");
        foreach (var button in sendButtons)
            button.Enabled = idle && (autoWindow.Checked || windowEnd > DateTimeOffset.UtcNow) &&
                snapshot?.Configuration.Mission == (button.Tag as string == "image" ? "image" : "message");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !this.disposing)
        {
            this.disposing = true; timer.Stop(); timer.Dispose(); lifetime.Cancel(); lifetime.Dispose();
            image.Image?.Dispose(); image.Image = null;
        }
        base.Dispose(disposing);
    }
}
