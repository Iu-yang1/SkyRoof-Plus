using SkyRoof.Telemetry;
using System.Globalization;

namespace SkyRoof;

/// <summary>Receive-side workspace of the approved ARICA-2 UI. RF requests will be bound
/// to the Station transaction service, not directly to the modem or CAT/PTT.</summary>
internal sealed class Arica2ReceiveWorkspace : UserControl
{
    private Arica2CaptureSession capture = new();
    private readonly ComboBox candidates = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    private readonly ListBox groups = new() { Dock = DockStyle.Fill };
    private readonly PictureBox picture = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom,
        BackColor = SystemColors.ControlDarkDark };
    private readonly Label progress = new() { Dock = DockStyle.Top, Height = 42 };
    private readonly ListBox messages = new() { Dock = DockStyle.Fill };
    private readonly ListBox events = new() { Dock = DockStyle.Fill };
    private byte[]? jpeg;
    private readonly Arica2CaptureArchive archive;
    private string capturePath;
    private bool dirty;
    private readonly System.Windows.Forms.Timer checkpointTimer = new() { Interval = 2000 };
    private string? checkpointError;

    private static string L(string en, string zh) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? zh : en;

    public Arica2ReceiveWorkspace(string archiveDirectory)
    {
        archive = new Arica2CaptureArchive(archiveDirectory);
        capturePath = archive.NewPath();
        Dock = DockStyle.Fill;
        var tabs = new TabControl { Dock = DockStyle.Fill };
        var images = new TabPage(L("Images", "图像接收"));
        var message = new TabPage(L("Messages", "消息交换"));
        var log = new TabPage(L("Communications", "通信记录"));
        tabs.TabPages.AddRange(new[] { images, message, log });
        Controls.Add(tabs);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        images.Controls.Add(layout);
        layout.Controls.Add(picture, 0, 0);
        var side = new Panel { Dock = DockStyle.Fill };
        side.Controls.Add(groups);
        side.Controls.Add(progress);
        side.Controls.Add(candidates);
        layout.Controls.Add(side, 1, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        layout.Controls.Add(actions, 0, 1);
        layout.SetColumnSpan(actions, 2);
        AddButton(actions, L("Recommend group", "推荐分包组"), (_, _) =>
        {
            if (candidates.SelectedItem is int command && capture.Progress(command)?.SuggestedGroupIndex is int index)
                groups.SelectedIndex = index;
        });
        AddButton(actions, L("Save JPEG", "保存图像"), (_, _) => SaveJpeg());
        AddButton(actions, L("Export KISS", "导出 KISS"), (_, _) => Export());
        AddButton(actions, L("Open KISS", "导入 KISS"), (_, _) => Import());
        AddButton(actions, L("New capture", "新建会话"), (_, _) =>
        {
            if (!Checkpoint()) return;
            capture = new Arica2CaptureSession();
            capturePath = archive.NewPath();
            dirty = true;
            RefreshCandidates();
            Checkpoint();
        });
        candidates.Format += (_, e) => { if (e.ListItem is int command) e.Value = $"Command 0x{command:X2}"; };
        candidates.FormattingEnabled = true;
        candidates.SelectedIndexChanged += (_, _) => RefreshImage();
        message.Controls.Add(messages);
        log.Controls.Add(events);
        var status = new Label { Dock = DockStyle.Bottom, Height = 24,
            Text = L("RX only — Station TX integration pending", "仅接收 — 台站发射链路待接入") };
        Controls.Add(status);
        try
        {
            if (archive.List().FirstOrDefault() is string latest)
            {
                capture = archive.Read(latest);
                capturePath = latest;
            }
        }
        catch (IOException ex) { AddEvent(events, ex.Message); }
        catch (UnauthorizedAccessException ex) { AddEvent(events, ex.Message); }
        RefreshCandidates();
        checkpointTimer.Tick += (_, _) => Checkpoint();
        checkpointTimer.Start();
    }

    private bool Checkpoint()
    {
        if (!dirty) return true;
        try
        {
            archive.Checkpoint(capturePath, capture);
            dirty = false;
            checkpointError = null;
            return true;
        }
        catch (IOException ex) { ReportCheckpointError(ex); }
        catch (UnauthorizedAccessException ex) { ReportCheckpointError(ex); }
        return false;
    }

    private void ReportCheckpointError(Exception error)
    {
        if (checkpointError == error.Message) return;
        checkpointError = error.Message;
        AddEvent(events, L("Capture save failed: ", "会话保存失败：") + error.Message);
    }

    private static void AddButton(FlowLayoutPanel panel, string text, EventHandler handler)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += handler;
        panel.Controls.Add(button);
    }

    // Called by TelemetryPanel's UI mailbox, never on the DSP worker.
    public void Accept(byte[] frame)
    {
        var outcome = capture.Accept(frame);
        if (outcome != Arica2PacketResult.NotImage)
        {
            if (outcome is Arica2PacketResult.Added or Arica2PacketResult.Conflict)
            {
                dirty = true;
                RefreshCandidates();
            }
            if (outcome != Arica2PacketResult.Duplicate &&
                Arica2Protocol.TryReadImagePacket(frame, out int command, out int packet))
                AddEvent(events, $"RX 0x{command:X2} #{packet:D3} {outcome}");
            return;
        }
        var response = Arica2MessageDecoder.Decode(frame);
        if (response != null)
        {
            AddEvent(messages, $"{response.Destination}: {response.Text}");
            AddEvent(events, $"RX {response.Kind}: {response.Destination}");
        }
    }

    private static void AddEvent(ListBox list, string text)
    {
        if (list.Items.Count >= 500) list.Items.RemoveAt(0);
        list.Items.Add($"{DateTime.UtcNow:HH:mm:ss}Z {text}");
        list.TopIndex = list.Items.Count - 1;
    }

    private void RefreshCandidates()
    {
        object? selected = candidates.SelectedItem;
        var ids = capture.CommandIds;
        if (!candidates.Items.Cast<int>().SequenceEqual(ids))
        {
            candidates.BeginUpdate();
            candidates.Items.Clear();
            candidates.Items.AddRange(ids.Cast<object>().ToArray());
            if (selected is int command && ids.Contains(command)) candidates.SelectedItem = command;
            else if (ids.Count > 0) candidates.SelectedIndex = 0;
            candidates.EndUpdate();
        }
        RefreshImage();
    }

    private void RefreshImage()
    {
        int selectedGroup = groups.SelectedIndex;
        groups.BeginUpdate();
        groups.Items.Clear();
        jpeg = null;
        if (candidates.SelectedItem is int command && capture.Progress(command) is { } state)
        {
            foreach (var group in state.Groups)
                groups.Items.Add($"{group.FirstPacketId:D3}–{group.LastPacketId:D3}     {group.Received}/25");
            if (selectedGroup >= 0 && selectedGroup < groups.Items.Count) groups.SelectedIndex = selectedGroup;
            else if (state.SuggestedGroupIndex is int suggestion) groups.SelectedIndex = suggestion;
            string summary = $"{state.Received}/325 ({state.Received / 325d:P1})";
            if (state.Conflicts > 0) summary += $"  |  {L("Conflicts", "冲突")}: {state.Conflicts}";
            byte[]? candidate = capture.ExtractJpeg(command);
            Arica2PartialImage? partial = candidate == null ? capture.RecoverPartial(command) : null;
            candidate ??= partial?.Jpeg;
            Bitmap? bitmap = null;
            if (candidate != null)
            {
                try
                {
                    using var stream = new MemoryStream(candidate);
                    using var image = Image.FromStream(stream, false, true);
                    bitmap = new Bitmap(image);
                    jpeg = candidate;
                }
                catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.ExternalException)
                { AddEvent(events, L("JPEG decode failed: ", "JPEG 解码失败：") + error.Message); }
            }
            ReplaceImage(bitmap);
            progress.Text = summary + Environment.NewLine +
                (jpeg == null ? L("Awaiting contiguous JPEG", "等待完整 JPEG 数据") :
                    partial is null ? L("JPEG decoded (candidate)", "JPEG 已解码（候选）") :
                    $"{L("Restart intervals", "重启区段")}: {partial.RecoveredCount}/120 · {L("partial preview", "部分恢复预览")}");
        }
        else
        {
            ReplaceImage(null);
            progress.Text = L("Waiting for image packets", "等待图像分包");
        }
        groups.EndUpdate();
    }

    private void ReplaceImage(Bitmap? next)
    {
        var previous = picture.Image;
        picture.Image = next;
        previous?.Dispose();
    }

    private void SaveJpeg()
    {
        if (jpeg is not byte[] imageBytes) return;
        using var dialog = new SaveFileDialog { Filter = "JPEG|*.jpg", FileName = "ARICA-2.jpg" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            RunFileOperation(() => File.WriteAllBytes(dialog.FileName, imageBytes));
    }

    private void Export()
    {
        using var dialog = new SaveFileDialog { Filter = "KISS LOG|*.log|Text|*.txt", FileName = "ARICA-2.log" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            RunFileOperation(() => { using var writer = File.CreateText(dialog.FileName); capture.WriteKissLog(writer); });
    }

    private void Import()
    {
        using var dialog = new OpenFileDialog { Filter = "KISS LOG|*.log;*.txt|All files|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (!Checkpoint()) return;
        RunFileOperation(() =>
        {
            using var reader = File.OpenText(dialog.FileName);
            capture = Arica2CaptureSession.ReadKissLog(reader);
            capturePath = archive.NewPath();
            dirty = true;
            RefreshCandidates();
            Checkpoint();
        });
    }

    private void RunFileOperation(Action action)
    {
        try { action(); }
        catch (IOException ex) { MessageBox.Show(this, ex.Message, "ARICA-2"); }
        catch (UnauthorizedAccessException ex) { MessageBox.Show(this, ex.Message, "ARICA-2"); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            checkpointTimer.Stop();
            Checkpoint();
            checkpointTimer.Dispose();
            ReplaceImage(null);
        }
        base.Dispose(disposing);
    }
}
