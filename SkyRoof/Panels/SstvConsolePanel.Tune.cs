using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SkyRoof.SSTV;

namespace SkyRoof;

public sealed partial class SstvConsolePanel
{
    private async Task TuneTxAsync()
    {
        if (txOperationStop != null || transmitSession.IsSending) return;
        if (txOutputBox.SelectedItem is not DeviceEntry output)
        {
            MessageBox.Show(this, UiLocalizationService.Get("Sstv.SelectTxRequirements"), "SSTV");
            return;
        }
        using var dialog = new Form { Text = UiLocalizationService.Get("Sstv.TuneTx"), ClientSize = new Size(340, 180),
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog };
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12) };
        var frequency = new NumericUpDown { Minimum = 300, Maximum = 3000, Value = 1750, Width = 110 };
        var duration = new NumericUpDown { Minimum = 1, Maximum = (decimal)SstvTxPolicy.MaximumAudioDurationSeconds, Value = 1, Width = 110 };
        var send = new Button { Text = UiLocalizationService.Get("Sstv.Transmit"), DialogResult = DialogResult.OK, AutoSize = true };
        layout.Controls.AddRange([new Label { AutoSize = true, Text = "Hz" }, frequency, new Label { AutoSize = true, Text = UiLocalizationService.Get("Sstv.TuneSeconds") }, duration, send]);
        dialog.Controls.Add(layout);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await SendTuneWaveAsync(output.Id, (double)frequency.Value, (double)duration.Value);
    }

    private async Task SendTuneWaveAsync(string outputId, double hz, double seconds)
    {
        string path = Path.Combine(Path.GetTempPath(), "SkyRoofSstvTune-" + Guid.NewGuid().ToString("N") + ".wav");
        using var operation = new CancellationTokenSource();
        txOperationStop = operation;
        txSendButton.Enabled = false;
        txStopButton.Enabled = true;
        txOutputBox.Enabled = false;
        bool pttAlert = false;
        try
        {
            await Task.Run(() => SstvTuneWaveExporter.Export(path, hz, seconds, operation.Token), operation.Token);
            await transmitSession.SendWavAsync(path, outputId, true,
                message => { if (!closed) txStatus.Text = message; }, operation.Token);
        }
        catch (OperationCanceledException)
        {
            if (!closed) txStatus.Text = UiLocalizationService.Get("Sstv.StatusWaveStopped");
        }
        catch (Exception error)
        {
            pttAlert = transmitSession.RequiresPttVerification;
            if (!closed) MessageBox.Show(this, pttAlert ? SstvTxPolicy.PttReleaseUnconfirmedMessage + "\n" + error.Message : error.Message,
                "SSTV", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            if (ReferenceEquals(txOperationStop, operation)) txOperationStop = null;
            TryDeleteTemporaryWave(path);
            CompleteTransmitUi(pttAlert);
        }
    }
}
