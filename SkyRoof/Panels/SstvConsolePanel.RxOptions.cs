using System;
using System.Windows.Forms;
using SkyRoof.SSTV;

namespace SkyRoof;

public sealed partial class SstvConsolePanel
{
    private void AddAdvancedRxControls(FlowLayoutPanel layout)
    {
        Add("Sstv.ManagedNative", receiveSession.ManagedNative, value => receiveSession.ManagedNative = value);
        Add("Sstv.AutoSyncStart", receiveSession.AutoStartBySync, value => receiveSession.AutoStartBySync = value);
        Add("Sstv.AutoRestart", receiveSession.AutoRestart, value => receiveSession.AutoRestart = value);
        Add("Sstv.AutoStop", receiveSession.AutoStop, value => receiveSession.AutoStop = value);

        var current = receiveSession.RasterOptions;
        var filter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
        filter.Items.AddRange(["Standard", "Fast video", "Low-noise video"]);
        filter.SelectedIndex = current.FilterPreset;
        var black = new NumericUpDown { Minimum = -100, Maximum = 100, Value = current.BlackOffsetHz, Width = 76 };
        var white = new NumericUpDown { Minimum = -100, Maximum = 100, Value = current.WhiteOffsetHz, Width = 76 };
        layout.Controls.AddRange([new Label { Text = "Video filter (next image)", AutoSize = true }, filter,
            new Label { Text = "Black ΔHz", AutoSize = true }, black,
            new Label { Text = "White ΔHz", AutoSize = true }, white]);
        filter.SelectedIndexChanged += (_, _) => UpdateVideo();
        black.ValueChanged += (_, _) => UpdateVideo();
        white.ValueChanged += (_, _) => UpdateVideo();
        void UpdateVideo() => receiveSession.RasterOptions = new(filter.SelectedIndex, (int)black.Value, (int)white.Value);

        void Add(string key, bool selected, Action<bool> apply)
        {
            var check = new CheckBox { AutoSize = true, Text = UiLocalizationService.Get(key), Checked = selected };
            check.CheckedChanged += (_, _) => apply(check.Checked);
            layout.Controls.Add(check);
        }
    }
}
