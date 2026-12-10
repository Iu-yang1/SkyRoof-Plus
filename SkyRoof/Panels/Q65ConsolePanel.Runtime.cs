using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Foundation.Digital;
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
            var device = rxDevice.SelectedItem as DeviceChoice ?? throw new InvalidOperationException("Select RX source.");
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
            rxStatus.Text = $"RX {geometry.Submode}: waiting for full UTC slot (restart RX to apply new settings)";
        }
        catch (Exception ex) { StopReceive(); rxStatus.Text = ex.Message; }
    }

    internal void AddSamplesFromSdr(DataEventArgs<float> e)
    {
        if (Volatile.Read(ref sdr)) Volatile.Read(ref receiver)?.Push(e);
    }

    private void StopReceive()
    {
        if (autoRunning) tx?.Cancel();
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
        try { await RefreshDopplerRxAsync(); }
        catch (Exception ex) { if (!closed) txStatus.Text = "CAT: " + ex.Message; }
        finally { astroBusy = false; }
    }

    private bool CompetingAudio() => ctx.Runtime.OtherAudioTxActive;

    private bool autoRunning;

    private async Task SendAsync(bool automatic = false)
    {
        if (tx != null) return;
        CancellationTokenSource? cancellation = null;
        try
        {
            var device = txDevice.SelectedItem as DeviceChoice ?? throw new InvalidOperationException("Select TX audio endpoint.");
            var radio = ctx.CatControl.Tx ?? throw new InvalidOperationException("No TX CAT engine; enable configured TX CAT or EME CAT Doppler.");
            var geometry = Geometry();
            string peer = dxCall.Text.Trim().ToUpperInvariant();
            string grid = ctx.Settings.User.Square.Trim().ToUpperInvariant();
            var sequence = automatic
                ? Ft4QsoSequence.ForQ65(ctx.Settings.User.Call, grid[..Math.Min(4, grid.Length)], peer, (int)attempts.Value)
                : null;
            if (automatic && catDoppler.Checked && (string.IsNullOrWhiteSpace(peer) || string.IsNullOrWhiteSpace(dxGrid.Text)))
                throw new InvalidOperationException("Set DX call and grid for two-station Doppler Auto QSO, or use CQ with CAT Doppler off.");
            if (automatic)
            {
                StartReceive();
                if (receiver == null) throw new InvalidOperationException("Auto QSO requires a running RX source.");
            }
            var rx = receiver;
            cancellation = new CancellationTokenSource();
            tx = cancellation;
            autoRunning = automatic;
            SetTxControls(false);
            var request = new LocalQ65Transmit.Request(geometry, message.Text.Trim(), (float)txHz.Value,
                (float)gain.Value / 100, device.Id, odd.Checked) { DelayMs = (long)delay.Value };
            var frequency = CaptureTxDoppler(radio, request.Hz);
            bool Conflict() => CompetingAudio() || !ReferenceEquals(ctx.CatControl.Tx, radio) ||
                (automatic && rx?.IsActive != true);
            Task<long> Transmit(string text, long minSlot, CancellationToken token) =>
                Task.Run(() => LocalQ65Transmit.SendAsync(request with
                    { Message = text, MinimumSlot = minSlot, TxFrequency = frequency }, radio, Conflict,
                    value => Post(() => txStatus.Text = value), token), token);
            if (sequence != null && rx != null)
                await LocalQ65AutoSession.RunAsync(sequence, (int)attempts.Value, Transmit,
                    rx.WaitForSlotAsync, value => { if (!closed) txStatus.Text = value; }, cancellation.Token);
            else
                await Transmit(request.Message, 0, cancellation.Token);
        }
        catch (OperationCanceledException) { if (!closed) txStatus.Text = "TX cancelled; check PTT status."; }
        catch (Exception ex) { if (!closed) txStatus.Text = ex.Message; }
        finally
        {
            tx = null;
            autoRunning = false;
            cancellation?.Dispose();
            if (closed || !q65Cat.Checked) ReleaseDoppler();
            if (!closed) SetTxControls(true);
        }
    }

    private void SetTxControls(bool enabled)
    {
        foreach (Control control in new Control[] { send, auto, mode, rxDevice, txDevice, rxHz, txHz,
            tolerance, avg, ap, eme, drift, dxCall, dxGrid, rfMHz, gain, delay, odd, attempts, start, q65Cat, catDoppler })
            control.Enabled = enabled;
    }
}
