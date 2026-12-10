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

    private int rxGeneration;
    private void StartReceive()
    {
        StopReceive();
        try
        {
            int generation = rxGeneration;
            var geometry = Geometry();
            var configuration = ReadRxConfiguration();
            var device = rxDevice.SelectedItem as DeviceChoice ?? throw new InvalidOperationException("Select RX source.");
            session.StartReceive(geometry, configuration, device.Id,
                (slot, rows) => Post(() => { if (generation == rxGeneration) ShowDecoded(geometry.Seconds, slot, rows); }),
                text => Post(() => { if (generation == rxGeneration) rxStatus.Text = text; }));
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
        rxGeneration++;
        session.StopReceive();
        rxStatus.Text = T("Stopped");
    }

    private void ShowDecoded(int seconds, long slot, Q65Decode[] rows)
    {
        var utc = DateTimeOffset.FromUnixTimeSeconds(slot * seconds);
        foreach (var row in rows)
        {
            AddDecode(row.Averaged ? averaged : decoded, utc, seconds, row);
            ObserveReport(row);
        }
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
        audioLevel.Text = session.Receiver is { } rx ? $"AF: {rx.AudioLevel:F1} dBFS · PCM {rx.CapturedSlots}/{rx.DroppedSlots} · FFT drop {rx.DroppedSpectrumFrames} · gaps {rx.Discontinuities}" : "AF: —";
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

    private bool operatorEdited, updatingMessage;
    private DateTimeOffset? armedUtc;
    private DateTime? qsoStarted;
    private int? receivedReport, sentReport;
    private string? reportPeer;

    private void ObserveReport(Q65Decode row)
    {
        var contact = LocalQ65AutoSession.ParseContact(row);
        if (contact == null || !string.Equals(contact.To, ctx.Settings.User.Call.Trim(), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(contact.From, dxCall.Text.Trim(), StringComparison.OrdinalIgnoreCase)) return;
        if (int.TryParse(contact.Exchange.TrimStart('R'), System.Globalization.NumberStyles.AllowLeadingSign,
            System.Globalization.CultureInfo.InvariantCulture, out int value))
        {
            reportPeer = contact.From; receivedReport = value;
        }
    }

    private void UpdateAutomaticMessage(Ft4QsoSequence sequence)
    {
        if (operatorEdited) return;
        updatingMessage = true;
        try
        {
            if (sequence.Peer is { } peer) dxCall.Text = peer;
            if (sequence.PeerGrid is { } grid) dxGrid.Text = grid;
            if (sequence.ReportSent is { } actual) report.Value = Math.Clamp(actual, (int)report.Minimum, (int)report.Maximum);
            GenerateMessages();
            if (sequence.Message is { } text)
            {
                for (int n = 0; n < txMessages.Length; n++)
                    nextTx[n].Checked = txMessages[n].Text == text;
                message.Text = text;
            }
            if (sequence.ReportReceived is { } received) { reportPeer = sequence.Peer; receivedReport = received; }
            if (sequence.ReportSent is { } sent) sentReport = sent;
        }
        finally { updatingMessage = false; }
    }

    private async Task SendAsync(bool automatic = false, bool tune = false)
    {
        if (session.State.TransmissionActive) return;
        CancellationTokenSource? cancellation = null;
        bool complete = false;
        try
        {
            var device = txDevice.SelectedItem as DeviceChoice ?? throw new InvalidOperationException(T("SelectTxDevice"));
            var radio = ctx.CatControl.Tx ?? throw new InvalidOperationException(T("NoTxCat"));
            var geometry = Geometry();
            string peer = dxCall.Text.Trim().ToUpperInvariant();
            string grid = ctx.Settings.User.Square.Trim().ToUpperInvariant();
            var sequence = automatic
                ? Ft4QsoSequence.ForQ65(ctx.Settings.User.Call, grid[..Math.Min(4, grid.Length)], peer, (int)attempts.Value)
                : null;
            if (q65Cat.Checked && SelectedDoppler is (Q65DopplerMode.FullToDx or Q65DopplerMode.OnDxEcho) && string.IsNullOrWhiteSpace(dxGrid.Text))
                throw new InvalidOperationException(T("RequireDxGrid"));
            if (automatic)
            {
                if (!session.State.Receiving) StartReceive();
                if (!session.State.Receiving) throw new InvalidOperationException(T("RequireMonitor"));
            }
            var rx = session.Receiver;
            cancellation = session.BeginTransmission(automatic);
            operatorEdited = false;
            SetTxControls(false);
            if (!tune) { qsoStarted = DateTime.UtcNow; sentReport = null; }
            long nextSlot = 0;
            bool Conflict() => CompetingAudio() || !ReferenceEquals(ctx.CatControl.Tx, radio);
            async Task<long> Transmit(string text, long minSlot, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                sendingMessage.Text = tune ? T("Tune") : text;
                var request = new LocalQ65Transmit.Request(geometry, text, (float)txHz.Value,
                    (float)gain.Value / 100, device.Id, odd.Checked)
                {
                    DelayMs = (long)delay.Value, MinimumSlot = minSlot, TuneSeconds = tune ? 15 : 0,
                    TxFrequency = CaptureTxDoppler(radio, (float)txHz.Value),
                    Armed = (utc, _) => Post(() => { armedUtc = utc; txStatus.Text = UiLocalizationService.Format("Q65.Armed", utc.ToString("HH:mm:ss.fff")); }),
                    PlaybackStarted = () => Post(() => { armedUtc = null; txStatus.Text = T(tune ? "Tuning" : "Transmitting"); })
                };
                bool requiresRx = session.State.AutomaticExchangeActive;
                long slot = await Task.Run(() => LocalQ65Transmit.SendAsync(request, radio,
                    () => Conflict() || (requiresRx && rx?.IsActive != true),
                    value => Post(() => { if (value == "PTT OFF confirmed.") txStatus.Text = T("PttOff"); }), token), token);
                if (slot >= 0)
                {
                    nextSlot = slot + 2;
                    RecordTransmission(slot, geometry.Seconds, text, request.Hz);
                    var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length == 3 && int.TryParse(words[2].TrimStart('R'), System.Globalization.NumberStyles.AllowLeadingSign,
                        System.Globalization.CultureInfo.InvariantCulture, out int sent)) sentReport = sent;
                }
                return slot;
            }
            if (tune) await Transmit("", 0, cancellation.Token);
            else
            {
                if (sequence != null && rx != null)
                {
                    await LocalQ65AutoSession.RunAsync(sequence, (int)attempts.Value, Transmit, rx.WaitForSlotAsync,
                        value => { if (!closed) txStatus.Text = value; }, cancellation.Token,
                        () => !operatorEdited && auto.Checked, UpdateAutomaticMessage);
                    complete = sequence.Stage == Ft4Exchange.Complete;
                    if (complete)
                    {
                        UpdateAutomaticMessage(sequence);
                        if (!closed) ShowLogQso();
                    }
                    else if (operatorEdited || !auto.Checked)
                    {
                        auto.Checked = false;
                        session.TakeManualControl();
                    }
                    else complete = true; // retry limit: end authorization
                }
                if (!complete)
                {
                    session.TakeManualControl();
                    while (!cancellation.IsCancellationRequested)
                        await Transmit(message.Text.Trim(), nextSlot, cancellation.Token);
                }
            }
        }
        catch (OperationCanceledException) { if (!closed) txStatus.Text = T("Cancelled"); }
        catch (Exception ex) { if (!closed) txStatus.Text = ex.Message; }
        finally
        {
            if (cancellation != null) session.EndTransmission(cancellation);
            if (closed || !q65Cat.Checked) ReleaseDoppler();
            if (!closed) { armedUtc = null; SetTxControls(true); sendingMessage.Text = string.Empty; }
        }
    }

    private void SetTxControls(bool enabled)
    {
        foreach (Control control in new Control[] { mode, period, submode, rxDevice, txDevice,
            dxCall, dxGrid, rfMHz, odd, attempts, start, q65Cat, dopplerMode })
            control.Enabled = enabled;
        send.Text = T(enabled ? "EnableTx" : "HaltTx");
    }
}
