using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Ipc;
using VE3NEA;

namespace SkyRoof;

internal sealed partial class Q65ConsolePanel
{
    private Q65Geometry Geometry() => Q65Codec.Geometry(mode.SelectedItem?.ToString() ?? "60B");

    private void StartReceive()
    {
        StopReceive();
        try
        {
            var geometry = Geometry();
            var configuration = new Q65RxConfiguration
            {
                RxHz = (float)rxHz.Value, ToleranceHz = (float)tolerance.Value,
                Averaging = avg.Checked, EmeDelay = eme.Checked, ApMode = ap.Checked ? 2u : 0u,
                MyCall = ctx.Settings.User.Call, HisCall = dxCall.Text.Trim().ToUpperInvariant(),
                HisGrid = dxGrid.Text.Trim().ToUpperInvariant(), MaxDrift = (uint)drift.Value
            };
            var device = rxDevice.SelectedItem as AudioDeviceEntry ?? throw new InvalidOperationException("Select RX source.");
            sdr = device.Id.Length == 0;
            receiver = new LocalQ65Receive(geometry, configuration,
                (slot, rows) => Post(() => ShowDecoded(geometry.Seconds, slot, rows)),
                text => Post(() => rxStatus.Text = text),
                spectrum => Interlocked.Exchange(ref latestSpectrum, spectrum));
            if (!sdr)
            {
                input = new InputSoundcard<float>(device.Id, 48000);
                input.SamplesAvailable += (_, e) => Volatile.Read(ref receiver)?.Push(e);
                input.Enabled = true;
                if (!input.IsRunning) throw new IOException("RX soundcard could not start.");
            }
            rxStatus.Text = $"RX {geometry.Submode}: waiting for full UTC slot";
        }
        catch (Exception ex) { StopReceive(); rxStatus.Text = ex.Message; }
    }

    internal void AddSamplesFromSdr(DataEventArgs<float> e)
    {
        if (Volatile.Read(ref sdr)) Volatile.Read(ref receiver)?.Push(e);
    }

    private void StopReceive()
    {
        Interlocked.Exchange(ref receiver, null)?.Dispose();
        input?.Dispose();
        input = null;
        rxStatus.Text = "RX stopped";
    }

    private void ShowDecoded(int seconds, long slot, Q65Decode[] rows)
    {
        var utc = DateTimeOffset.FromUnixTimeSeconds(slot * seconds);
        foreach (var row in rows)
            decoded.Rows.Add(utc.ToString("HH:mm:ss"), row.SnrDb.ToString("F1"), row.DtSeconds.ToString("F2"),
                row.FrequencyHz.ToString("F1"), row.ApType.ToString(), row.Text);
        while (decoded.Rows.Count > 1000) decoded.Rows.RemoveAt(0);
        if (decoded.Rows.Count > 0) decoded.FirstDisplayedScrollingRowIndex = decoded.Rows.Count - 1;
        rxStatus.Text = $"{utc:HH:mm:ss} UTC: {rows.Length} decoded";
    }

    private async Task RefreshAstronomyAsync()
    {
        var spectrum = Interlocked.Exchange(ref latestSpectrum, null);
        if (spectrum != null) waterfall.Push(spectrum);
        if (astroBusy) return;
        astroBusy = true;
        string local = ctx.Settings.User.Square, peer = dxGrid.Text.Trim();
        double altitude = ctx.Settings.User.Altitude, hz = (double)rfMHz.Value * 1e6;
        try
        {
            string value = await Task.Run(() => Q65Astronomy.Read(local, altitude, peer, hz, DateTimeOffset.UtcNow));
            if (!closed) astro.Text = value;
        }
        catch (Exception ex) { if (!closed) astro.Text = "Moon: " + ex.Message; }
        finally { astroBusy = false; }
    }

    private bool CompetingAudio() => ctx.CwTransmit?.TxCatWritesFrozen == true ||
        ctx.Ft4ConsolePanel?.Sender?.Mode is SenderMode.Sending or SenderMode.Tuning;

    private async Task SendAsync()
    {
        if (tx != null) return;
        var cancellation = new CancellationTokenSource();
        tx = cancellation;
        send.Enabled = false;
        try
        {
            var device = txDevice.SelectedItem as AudioDeviceEntry ?? throw new InvalidOperationException("Select TX audio endpoint.");
            var radio = ctx.CatControl.Tx ?? throw new InvalidOperationException("No TX CAT engine.");
            var request = new LocalQ65Transmit.Request(Geometry(), message.Text.Trim(), (float)txHz.Value,
                (float)gain.Value / 100, device.Id, odd.Checked, (long)delay.Value);
            await Task.Run(() => LocalQ65Transmit.SendAsync(request, radio,
                CompetingAudio, text => Post(() => txStatus.Text = text), cancellation.Token));
        }
        catch (OperationCanceledException) { if (!closed) txStatus.Text = "TX cancelled; check PTT status."; }
        catch (Exception ex) { if (!closed) txStatus.Text = ex.Message; }
        finally
        {
            tx = null;
            cancellation.Dispose();
            if (!closed) send.Enabled = true;
        }
    }
}
