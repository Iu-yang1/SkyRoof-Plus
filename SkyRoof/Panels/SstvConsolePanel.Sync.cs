using System;
using System.Drawing;
using System.Windows.Forms;
using SkyRoof.SSTV;

namespace SkyRoof;

public sealed partial class SstvConsolePanel
{
    private void ShowSyncControls()
    {
        using var dialog = new Form
        {
            Text = UiLocalizationService.Get("Sstv.Sync"), StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(500, 600), FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false
        };
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        var slant = new CheckBox { AutoSize = true, Text = UiLocalizationService.Get("Sstv.AutoSlant"), Checked = receiveSession.AutoSlant };
        var resync = new CheckBox { AutoSize = true, Text = UiLocalizationService.Get("Sstv.AutoResync"), Checked = receiveSession.AutoResync };
        var value = new NumericUpDown { Minimum = -1000, Maximum = 1000, Increment = 1, Width = 110, Value = imageSlantCorrection.Value };
        var status = new Label { AutoSize = true, MaximumSize = new Size(390, 0), Text = UiLocalizationService.Get("Sstv.SyncWait") };
        layout.Controls.AddRange([slant, resync, new Label { AutoSize = true, Text = UiLocalizationService.Get("Sstv.ImageSlant") + " (ppm)" }, value, status]);
        AddAdvancedRxControls(layout);
        var trace = new SstvSyncTraceView { Width = 450, Height = 110 };
        layout.Controls.Add(trace);
        AddBufferControls(layout, dialog, value);
        dialog.Controls.Add(layout);
        slant.CheckedChanged += (_, _) => receiveSession.AutoSlant = slant.Checked;
        resync.CheckedChanged += (_, _) => receiveSession.AutoResync = resync.Checked;
        value.ValueChanged += (_, _) => imageSlantCorrection.Value = value.Value;
        SstvSyncClockSnapshot latest = default;
        object gate = new();
        int version = 0, displayed = -1;
        void Update(SstvSyncClockSnapshot snapshot) { lock (gate) { latest = snapshot; version++; } }
        using var timer = new System.Windows.Forms.Timer { Interval = 250 };
        timer.Tick += (_, _) =>
        {
            SstvSyncClockSnapshot snapshot;
            int current;
            lock (gate) { snapshot = latest; current = version; }
            if (current != displayed) { displayed = current; trace.Append(snapshot); }
            status.Text = snapshot.Observations == 0 ? UiLocalizationService.Get("Sstv.SyncWait") :
                $"{snapshot.Observations} sync · {snapshot.ClockPpm:+0.0;-0.0;0.0} ppm · RMS {snapshot.RmsSamples / 48:F2} ms";
        };
        receiveSession.SyncClockUpdated += Update;
        try { timer.Start(); dialog.ShowDialog(this); }
        finally { receiveSession.SyncClockUpdated -= Update; }
    }
}
