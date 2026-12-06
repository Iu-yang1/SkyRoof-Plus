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
    private void AddBufferControls(FlowLayoutPanel layout, Form dialog, NumericUpDown clock)
    {
        var phase = new NumericUpDown { Minimum = -2000, Maximum = 2000, DecimalPlaces = 2, Increment = .1m, Width = 110 };
        var status = new Label { AutoSize = true, MaximumSize = new Size(410, 0) };
        var save = new Button { AutoSize = true, Text = UiLocalizationService.Get("Sstv.SaveRxAudio") };
        var redraw = new Button { AutoSize = true, Text = UiLocalizationService.Get("Sstv.RedrawRx") };
        layout.Controls.AddRange([new Label { AutoSize = true, Text = UiLocalizationService.Get("Sstv.PhaseMs") }, phase, save, redraw, status]);
        save.Click += async (_, _) =>
        {
            using var file = new SaveFileDialog { Filter = "WAV (*.wav)|*.wav", FileName = "SSTV-RX.wav" };
            if (file.ShowDialog(dialog) != DialogResult.OK) return;
            await BufferActionAsync(save, status, () => SaveRecentAudioAsync(file.FileName));
        };
        redraw.Click += async (_, _) =>
        {
            int ppm = (int)clock.Value;
            double phaseMs = (double)phase.Value;
            int correction = receiveSession.ManualCorrectionHz;
            bool automatic = receiveSession.AutoVisEnabled;
            await BufferActionAsync(redraw, status, () => RedrawRecentAudioAsync(ppm, phaseMs, correction, automatic));
        };
    }

    private static async Task BufferActionAsync(Button action, Label status, Func<Task> run)
    {
        action.Enabled = false;
        try { await run(); if (!status.IsDisposed) status.Text = UiLocalizationService.Get("Sstv.BufferDone"); }
        catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        { if (!status.IsDisposed) status.Text = error.Message; }
        finally { if (!action.IsDisposed) action.Enabled = true; }
    }

    private SstvRxCapture GetRecentCapture()
    {
        var capture = receiveSession.CaptureRecentAudio();
        if (capture == null || capture.Pcm.Length == 0)
            throw new InvalidOperationException(UiLocalizationService.Get("Sstv.BufferEmpty"));
        return capture;
    }

    private async Task SaveRecentAudioAsync(string path)
    {
        var capture = GetRecentCapture();
        await Task.Run(() => capture.SaveWav(path));
    }

    private async Task RedrawRecentAudioAsync(int ppm, double phaseMs, int correction, bool automatic)
    {
        var capture = GetRecentCapture();
        var manual = rxModeBox.SelectedItem as SstvTxModeProfile;
        var raster = receiveSession.RasterOptions;
        string path = Path.Combine(Path.GetTempPath(), "SkyRoofSstvRx-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            using var result = await Task.Run(() =>
            {
                capture.SaveWav(path);
                var identity = capture.Anchor?.HasVis != false ? SstvVisModeIdentifier.DetectWave(path, correction) : null;
                var mode = manual ?? identity?.Profile ?? capture.Anchor?.Mode
                    ?? throw new InvalidOperationException(UiLocalizationService.Get("Sstv.SelectManualRxMode"));
                double offset = automatic && identity.HasValue ? identity.Value.FrequencyOffsetHz - correction : -correction;
                var image = SstvOfflineRasterDecoder.Decode(path, mode, identity?.LeadingAudio ?? default,
                    offset, ppm, new SstvRasterReplayOptions(capture.Anchor?.HasVis == false, phaseMs, Raster: raster));
                return new RedrawnRaster(image, mode.Name);
            });
            if (!closed) ShowReceivedSstv(result.Image, result.Mode, true, null);
        }
        finally { TryDeleteTemporaryWave(path); }
    }

    private sealed record RedrawnRaster(Bitmap Image, string Mode) : IDisposable
    {
        public void Dispose() => Image.Dispose();
    }
}
