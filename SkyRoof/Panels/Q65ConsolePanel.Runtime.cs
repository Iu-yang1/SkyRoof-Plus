using SkyRoof.Remote.Dsp;
using SkyRoof.Orbit.Contracts;
using SkyRoof.Remote.Foundation.Digital;
using SkyRoof.Remote.Ipc;
using VE3NEA;

namespace SkyRoof;

internal sealed partial class Q65ConsolePanel
{
    private Q65Geometry Geometry() => Q65Codec.Geometry(mode.SelectedItem?.ToString() ?? "60B");

    private Q65RxConfiguration ReadRxConfiguration() => new()
    {
        RxHz = (float)rxHz.Value, ToleranceHz = (float)tolerance.Value,
        Averaging = avg.Checked, EmeDelay = eme.Checked, ApMode = ap.Checked ? 2u : 0u,
        MyCall = ctx.Settings.User.Call, HisCall = dxCall.Text.Trim().ToUpperInvariant(),
        HisGrid = dxGrid.Text.Trim().ToUpperInvariant(), MaxDrift = (uint)drift.Value
    };

    private void UpdateRxConfiguration() => session.Receiver?.UpdateConfiguration(ReadRxConfiguration());

    private void RestartRxIfMonitoring()
    {
        if (session.State.Receiving && !session.State.TransmissionActive) StartReceive();
    }

    private async Task RedecodeAsync()
    {
        try { if (session.Receiver is { } rx) await rx.RedecodeAsync(); }
        catch (Exception ex) { if (!closed) rxStatus.Text = ex.Message; }
    }

    private void StartReceive()
    {
        StopReceive();
        try
        {
            var geometry = Geometry();
            var configuration = ReadRxConfiguration();
            var device = rxDevice.SelectedItem as DeviceChoice ?? throw new InvalidOperationException("Select RX source.");
            session.StartReceive(geometry, configuration, device.Id,
                (slot, rows) => Post(() => ShowDecoded(geometry.Seconds, slot, rows)),
                text => Post(() => rxStatus.Text = text));
            rxStatus.Text = UiLocalizationService.Format("Q65.WaitSlot", geometry.Submode);
        }
        catch (Exception ex) { StopReceive(); rxStatus.Text = ex.Message; }
    }

    internal void AddSamplesFromSdr(DataEventArgs<float> e)
    {
        session.PushSdr(e);
    }

    private void StopReceive()
    {
        session.StopReceive();
        rxStatus.Text = T("Stopped");
    }

    private void ShowDecoded(int seconds, long slot, Q65Decode[] rows)
    {
        var utc = DateTimeOffset.FromUnixTimeSeconds(slot * seconds);
        foreach (var row in rows)
            AddDecode(row.Averaged ? averaged : decoded, utc, row);
        rxStatus.Text = UiLocalizationService.Format("Q65.Decoded", utc.ToString("HH:mm:ss"), rows.Length);
    }

    private (string Local, double Height, string Peer)? windowKey;
    private DateTimeOffset nextWindow;
    private bool windowBusy;

    private async Task UpdateCommonWindowAsync(string local, double height, string peer)
    {
        var key = (local, height, peer);
        if (windowBusy || (windowKey == key && DateTimeOffset.UtcNow < nextWindow)) return;
        windowBusy = true;
        windowKey = key;
        MoonWindow = null;
        WindowError = null;
        try
        {
            var value = await Task.Run(() => Q65Astronomy.CommonWindow(local, height, peer, DateTimeOffset.UtcNow));
            if (!closed && dxGrid.Text.Trim() == peer && ctx.Settings.User.Square == local) MoonWindow = value;
        }
        catch (Exception ex) { if (!closed) WindowError = ex.Message; }
        finally { windowBusy = false; nextWindow = DateTimeOffset.UtcNow.AddMinutes(5); }
    }

    private async Task RefreshAstronomyAsync()
    {
        var spectrum = session.TakeSpectrum();
        if (spectrum != null) ctx.Q65WideGraphPanel?.Push(spectrum);
        UpdateTimeBar();
        audioLevel.Text = session.Receiver is { } rx ? $"AF: {rx.AudioLevel:F1} dBFS" : "AF: —";
        if (astroBusy) return;
        astroBusy = true;
        string local = ctx.Settings.User.Square, peer = dxGrid.Text.Trim();
        double altitude = ctx.Settings.User.Altitude, hz = (double)rfMHz.Value * 1e6;
        _ = UpdateCommonWindowAsync(local, altitude, peer);
        try
        {
            try { await RefreshDopplerRxAsync(); }
            catch (Exception ex) { if (!closed) txStatus.Text = "CAT: " + ex.Message; }
            var value = await Task.Run(() => Q65Astronomy.ReadSnapshot(local, altitude, peer, hz, DateTimeOffset.UtcNow));
            if (!closed && ctx.Settings.User.Square == local && dxGrid.Text.Trim() == peer)
            {
                AstronomySnapshot = value;
                AstronomyError = null;
            }
        }
        catch (Exception ex) { if (!closed) { AstronomySnapshot = null; AstronomyError = ex.Message; } }
        finally { astroBusy = false; }
    }

    private bool CompetingAudio() => ctx.Runtime.OtherAudioTxActive;

    private async Task SendAsync(bool automatic = false)
    {
        if (session.State.TransmissionActive) return;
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
            if (automatic && q65Cat.Checked && SelectedDoppler is (Q65DopplerMode.FullToDx or Q65DopplerMode.OnDxEcho) && (string.IsNullOrWhiteSpace(peer) || string.IsNullOrWhiteSpace(dxGrid.Text)))
                throw new InvalidOperationException("Set DX call and grid for two-station Doppler Auto QSO, or use CQ with CAT Doppler off.");
            if (automatic)
            {
                if (!session.State.Receiving) StartReceive();
                if (!session.State.Receiving) throw new InvalidOperationException("Auto QSO requires a running RX source.");
            }
            var rx = session.Receiver;
            cancellation = session.BeginTransmission(automatic);
            SetTxControls(false);
            sendingMessage.Text = message.Text;
            var request = new LocalQ65Transmit.Request(geometry, message.Text.Trim(), (float)txHz.Value,
                (float)gain.Value / 100, device.Id, odd.Checked) { DelayMs = (long)delay.Value };
            var frequency = CaptureTxDoppler(radio, request.Hz);
            bool Conflict() => CompetingAudio() || !ReferenceEquals(ctx.CatControl.Tx, radio) ||
                (automatic && rx?.IsActive != true);
            Task<long> Transmit(string text, long minSlot, CancellationToken token) =>
                Task.Run(() => LocalQ65Transmit.SendAsync(request with
                    { Message = text, MinimumSlot = minSlot, TxFrequency = frequency }, radio, Conflict,
                    value => Post(() => { txStatus.Text = value; sendingMessage.Text = text; }), token), token);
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
            if (cancellation != null) session.EndTransmission(cancellation);
            if (closed || !q65Cat.Checked) ReleaseDoppler();
            if (!closed) { SetTxControls(true); sendingMessage.Text = string.Empty; }
        }
    }

    private void SetTxControls(bool enabled)
    {
        foreach (Control control in new Control[] { send, auto, mode, period, submode, rxDevice, txDevice, rxHz, txHz,
            tolerance, avg, ap, eme, drift, dxCall, dxGrid, rfMHz, gain, delay, odd, attempts, start, q65Cat, dopplerMode })
            control.Enabled = enabled;
    }
}
