using SkyRoof.Remote.Foundation.Digital;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private readonly ComboBox mskPeriod = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 65 };
    private readonly NumericUpDown nativeTolerance = new() { Minimum = 1, Maximum = 1000, Value = 100, Width = 80 };

    private void AddNativeDigitalControls(FlowLayoutPanel layout)
    {
        mskPeriod.Items.AddRange(new object[] { 5, 10, 15, 30 });
        mskPeriod.SelectedIndex = 2;
        layout.Controls.Add(Row("MSK144 period (s)", mskPeriod, "RX tolerance Hz", nativeTolerance,
            ActionButton("START NATIVE RX", () => ConfigureNativeRxAsync(true)),
            ActionButton("STOP NATIVE RX", () => ConfigureNativeRxAsync(false))));
    }

    private int NativePeriod => digitalMode.Text == "MSK144" ? (int)(mskPeriod.SelectedItem ?? 15) : 0;

    private async Task ConfigureNativeRxAsync(bool enabled)
    {
        string mode = digitalMode.Text;
        if (enabled && mode is not ("FT8" or "MSK144" or "WSPR"))
            throw new ArgumentException("Select FT8, MSK144 or WSPR.");
        var result = await client.ConfigureNativeDigitalAsync(new NativeDigitalRxConfiguration
        {
            Enabled = enabled, Mode = mode, PeriodSeconds = NativePeriod,
            RxHz = float.Parse(digitalAudioHz.Text, System.Globalization.CultureInfo.InvariantCulture),
            ToleranceHz = (float)nativeTolerance.Value
        }, lifetime.Token);
        digitalStatus.Text = $"{result.Mode} RX · {(result.Enabled ? "running" : "disabled")}";
        if (enabled) resultKind.SelectedItem = StationSignalKind.StationSignalNativeDigital;
    }

    private async Task<(EncodedWaveform Waveform, long Target)> PrepareNativeDigitalAsync(float audioHz, float gain, CancellationToken token)
    {
        string mode = digitalMode.Text;
        var encoded = await client.EncodeNativeDigitalAsync(new NativeDigitalEncodeRequest
        { Mode = mode, Message = digitalMessage.Text, AudioHz = audioHz, Gain = gain, PeriodSeconds = NativePeriod }, token);
        long now = (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) * 100;
        return (encoded.Waveform, NativeDigitalSlotTiming.Next(now, encoded.SlotSeconds,
            encoded.TxStartSamples12K, TxDelay(mode), digitalOdd.Checked));
    }
}
