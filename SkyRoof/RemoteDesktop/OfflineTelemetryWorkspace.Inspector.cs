using System.Text.Json;
using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private TabPage BuildResults()
    {
        var page = new TabPage("Replay results");
        _frames.Columns.Add("Time (s)", 95);
        _frames.Columns.Add("Framing", 125);
        _frames.Columns.Add("CRC", 100);
        _frames.Columns.Add("SNR (dB)", 90);
        _frames.Columns.Add("CFO (Hz)", 90);
        _frames.Columns.Add("Bytes", 70);
        _frames.Name = "ReplayFrameList";
        _frames.VirtualMode = true;
        _frames.RetrieveVirtualItem += (_, args) => args.Item = new ListViewItem(_frameRows[args.ItemIndex].Columns);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _history.Width = 165;
        _details.Click += (_, _) => ShowInspector(_inspectorSplit.Panel2Collapsed);
        layout.Controls.Add(Row(ButtonFor("History", ListJobsAsync), _history, _frameCount, _details,
            ButtonFor("Export frames", () => SaveAsync("frames.jsonl")), _showFailedEvents), 0, 0);
        _showFailedEvents.CheckedChanged += (_, _) => _eventTrack.Invalidate();
        layout.Controls.Add(_frames, 0, 1);
        page.Controls.Add(layout);
        return page;
    }

    private Control BuildInspector()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(5) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(Row(LabelFor("Frame details"), ButtonFor("Close", () => { ShowInspector(false); return Task.CompletedTask; }),
            ButtonFor("Locate frame", () => { LocateSelectedFrame(); return Task.CompletedTask; }), _pinFrame), 0, 0);
        _pinFrame.CheckedChanged += (_, _) => { if (!_pinFrame.Checked) ShowSelectedFrame(); };
        var tabs = _inspectorTabs;
        var parsed = new TabPage("Parsed fields");
        _fieldGrid.Columns.Add("Field", 150);
        _fieldGrid.Columns.Add("Value", 170);
        _fieldGrid.Columns.Add("Raw value", 90);
        _fieldGrid.Columns.Add("Bit offset", 75);
        _fieldGrid.Columns.Add("Bit length", 75);
        parsed.Controls.Add(_fieldGrid);
        parsed.Controls.Add(Row(ButtonFor("Locate bytes", () => { LocateFieldBytes(); return Task.CompletedTask; })));
        var raw = new TabPage("Raw frame");
        raw.Controls.Add(_frameDetails);
        var rawActions = Row(ButtonFor("Locate field", () => { LocateByteField(); return Task.CompletedTask; }), ButtonFor("Copy HEX", CopyInspectedHexAsync), ButtonFor("Save frame BIN", SaveInspectedBinAsync));
        rawActions.Dock = DockStyle.Top;
        raw.Controls.Add(rawActions);
        tabs.TabPages.Add(parsed);
        tabs.TabPages.Add(raw);
        var signal = new TabPage("Signal quality");
        signal.Controls.Add(_frameSignalDetails);
        tabs.TabPages.Add(signal);
        layout.Controls.Add(tabs, 0, 1);
        return layout;
    }

    private void ShowInspector(bool visible)
    {
        if (!visible) { _inspectorSplit.Panel2Collapsed = true; return; }
        if (!_inspectorSplit.Panel2Collapsed) return;
        _inspectorSplit.Panel2Collapsed = false;
        int width = _inspectorSplit.ClientSize.Width - _inspectorSplit.SplitterWidth;
        if (width >= _inspectorSplit.Panel1MinSize + _inspectorSplit.Panel2MinSize)
        {
            int preferred = Math.Min(width / 2, (int)Math.Round(_inspectorLogicalWidth * DeviceDpi / 96.0));
            _inspectorSplit.SplitterDistance = Math.Clamp(width - preferred, _inspectorSplit.Panel1MinSize, width - _inspectorSplit.Panel2MinSize);
        }
    }

    private void PaintEventTrack(Graphics graphics)
    {
        double duration = _currentJob is { SampleRate: > 0 } job ? job.EndSample / (double)job.SampleRate : SeekDuration;
        if (duration <= 0 || _eventTrack.Width <= 1) return;
        using var verified = new Pen(Color.FromArgb(85, 197, 150), 2);
        using var failed = new Pen(Color.FromArgb(220, 163, 77), 2);
        foreach (var row in _frameRows)
        {
            if (row.Time is not double time || (row.Verified != true && !_showFailedEvents.Checked)) continue;
            float x = (float)(Math.Clamp(time / duration, 0, 1) * (_eventTrack.Width - 1));
            graphics.DrawLine(row.Verified == true ? verified : failed, x, 3, x, _eventTrack.Height - 3);
        }
    }

    private void SelectEventAt(int x)
    {
        double duration = _currentJob is { SampleRate: > 0 } job ? job.EndSample / (double)job.SampleRate : SeekDuration;
        if (duration <= 0 || _eventTrack.Width <= 1) return;
        double closest = 8;
        int selected = -1;
        for (int i = 0; i < _frameRows.Count; i++)
        {
            var row = _frameRows[i];
            if (row.Time is not double time || (row.Verified != true && !_showFailedEvents.Checked)) continue;
            double distance = Math.Abs(x - time / duration * (_eventTrack.Width - 1));
            if (distance < closest) { closest = distance; selected = i; }
        }
        if (selected < 0) return;
        _tabs.SelectedIndex = 0;
        _frames.SelectedIndices.Clear();
        _frames.SelectedIndices.Add(selected);
        _frames.EnsureVisible(selected);
        ShowInspector(true);
    }

    private void LocateSelectedFrame()
    {
        if (!_seek.Enabled || _inspectedFrame is not string raw) return;
        using var doc = JsonDocument.Parse(raw);
        if (!doc.RootElement.TryGetProperty("recordingSeconds", out var t) || !t.TryGetDouble(out double seconds) || !double.IsFinite(seconds)) return;
        if (!doc.RootElement.TryGetProperty("recordingId", out var recording) || recording.GetString() is not { } id ||
            !Guid.TryParse(id, out var frameId) || !Guid.TryParse(SeekableJob()?.RecordingId ?? _info?.Input.RecordingId, out var currentId) || frameId != currentId) return;
        SetSeekTarget(seconds);
    }

}
