using System;
using System.Linq;
using System.Windows.Forms;
using SkyRoof.SSTV;

namespace SkyRoof;

public sealed partial class SstvConsolePanel
{
    private readonly CheckBox txFollowRx = new() { AutoSize = true, Tag = "Sstv.TxFollowRx" };
    private readonly NumericUpDown txClockPpm = new() { Minimum = -1000, Maximum = 1000, Increment = 1 };
    private readonly NumericUpDown txLevel = new() { Minimum = 0, Maximum = 100, Value = 100, Increment = 1 };

    private void InitializeAdvancedSstvControls()
    {
        txFollowRx.Text = UiLocalizationService.Get("Sstv.TxFollowRx");
        txFollowRx.CheckedChanged += (_, _) => { if (lastReceivedMode != null) FollowReceivedSstvMode(lastReceivedMode); };
    }

    private SstvTxWaveOptions CurrentTxWaveOptions() => new((double)txClockPpm.Value, (double)txLevel.Value / 100);

    private void FollowReceivedSstvMode(string name)
    {
        if (!txFollowRx.Checked || transmitSession.IsSending || txOperationStop != null) return;
        var mode = SstvTxModeProfile.All.FirstOrDefault(x =>
            string.Equals(x.Name.Replace(" ", ""), name.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));
        if (mode != null) modeBox.SelectedItem = mode;
    }
}
