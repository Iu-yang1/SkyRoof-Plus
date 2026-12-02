using System.Globalization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private readonly ComboBox ctcssSelection = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 85 };
    private readonly Label ctcssStatus = new() { AutoSize = true };

    private FlowLayoutPanel CreateCtcssRow()
    {
        ctcssSelection.Items.Add("Off");
        foreach (int tone in CtcssTonePolicy.StandardTones)
            ctcssSelection.Items.Add((tone / 10.0).ToString("F1", CultureInfo.InvariantCulture));
        ctcssSelection.SelectedIndex = 1;
        return Row("TX CTCSS Hz", ctcssSelection, ActionButton("APPLY TX TONE", ApplyCtcssAsync), ctcssStatus);
    }

    private async Task ApplyCtcssAsync()
    {
        int tone = ctcssSelection.SelectedIndex == 0 ? 0 : CtcssTonePolicy.StandardTones[ctcssSelection.SelectedIndex - 1];
        ShowRadio(await client.SetCtcssAsync(tone, lifetime.Token));
    }

    private void UpdateCtcssReadback(DeviceSnapshot radioState)
    {
        ctcssStatus.Text = !radioState.HasConfiguredCtcssTenthsHz ? "Unmanaged" :
            $"Policy: {radioState.ConfiguredCtcssTenthsHz / 10.0:F1} Hz · {radioState.CtcssApplyState}";
    }
}
