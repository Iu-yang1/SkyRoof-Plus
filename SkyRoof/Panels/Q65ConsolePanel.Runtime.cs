using SkyRoof.Remote.Dsp;
using SkyRoof.Orbit.Contracts;
using SkyRoof.Remote.Foundation.Digital;
using SkyRoof.Remote.Ipc;
using VE3NEA;

namespace SkyRoof;

internal sealed partial class Q65ConsolePanel
{
    private Q65Status currentRxStatus = new("Stopped"), currentTxStatus = new("Idle");

    private void SetRxStatus(Q65Status value) { currentRxStatus = value; rxStatus.Text = value.Format(); }
    private void SetTxStatus(Q65Status value) { currentTxStatus = value; txStatus.Text = value.Format(); }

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
        catch (Exception ex) { if (!closed) SetRxStatus(new("RxError", ex.Message)); }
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
            var device = rxDevice.SelectedItem as DeviceChoice ?? throw new InvalidOperationException(T("SelectRxDevice"));
            session.StartReceive(geometry, configuration, device.Id,
                (slot, rows) => Post(() => { if (generation == rxGeneration) ShowDecoded(geometry.Seconds, slot, rows); }),
                value => Post(() => { if (generation == rxGeneration) SetRxStatus(value); }));
            SetRxStatus(new("WaitSlot", geometry.Submode));
        }
        catch (Exception ex) { StopReceive(); SetRxStatus(new("RxError", ex.Message)); }
    }

    internal void AddSamplesFromSdr(DataEventArgs<float> e)
    {
        session.PushSdr(e);
    }

    private void StopReceive()
    {
        rxGeneration++;
        session.StopReceive();
        SetRxStatus(new("Stopped"));
    }

    private void ShowDecoded(int seconds, long slot, Q65Decode[] rows)
    {
        var utc = DateTimeOffset.FromUnixTimeSeconds(slot * seconds);
        rows = session.Receiver?.CurrentRows(rows) ?? [];
        foreach (var row in rows)
        {
            AddDecode(row.Averaged ? averaged : decoded, utc, seconds, row);
            if (!row.ManualRetry) ObserveReport(row);
        }
        SetRxStatus(new("Decoded", utc.ToString("HH:mm:ss"), rows.Length));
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
        UpdateTimeBar();
        audioLevel.Text = session.Receiver is { } rx ? UiLocalizationService.Format("Q65.RxDiagnostics", rx.AudioLevel, rx.CapturedSlots, rx.DroppedSlots, rx.DroppedSpectrumFrames, rx.Discontinuities) : "AF: —";
        if (astroBusy) return;
        astroBusy = true;
        string local = ctx.Settings.User.Square, peer = dxGrid.Text.Trim();
        double altitude = ctx.Settings.User.Altitude, hz = (double)rfMHz.Value * 1e6;
        _ = UpdateCommonWindowAsync(local, altitude, peer);
        try
        {
            try { await RefreshDopplerRxAsync(); }
            catch (Exception ex) { if (!closed) SetTxStatus(new("CatError", ex.Message)); }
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

    private bool updatingMessage;
    private int autoEpoch;
    private CancellationTokenSource? autoReceiveWait;

    private void OnAutoChanged()
    {
        autoEpoch++;
        autoReceiveWait?.Cancel();
        if (!auto.Checked) session.TakeManualControl();
    }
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
        if (!auto.Checked) return;
        updatingMessage = true;
        try
        {
            if (sequence.Peer is { } peer) dxCall.Text = peer;
            if (sequence.PeerGrid is { } grid) dxGrid.Text = grid;
            if (sequence.ReportSent is { } actual) report.Value = Math.Clamp(actual, (int)report.Minimum, (int)report.Maximum);
            RefreshGeneratedMessages();
            if (sequence.Message is { } text)
            {
                foreach (var (box, index) in txMessages.Select((box, index) => (box, index)))
                    nextTx[index].Checked = box.Text == text;
                message.Text = text;
            }
            if (sequence.ReportReceived is { } received) { reportPeer = sequence.Peer; receivedReport = received; }
            if (sequence.ReportSent is { } sent) sentReport = sent;
        }
        finally { updatingMessage = false; }
    }

    private sealed record TxContext(Q65Geometry Geometry, CatControlEngine Radio, string DeviceId, bool Tune);

    private async Task SendAsync(bool automatic = false, bool tune = false)
    {
        if (session.State.TransmissionActive) return;
        CancellationTokenSource? cancellation = null;
        try
        {
            var device = txDevice.SelectedItem as DeviceChoice ?? throw new InvalidOperationException(T("SelectTxDevice"));
            var radio = ctx.CatControl.Tx ?? throw new InvalidOperationException(T("NoTxCat"));
            var context = new TxContext(Geometry(), radio, device.Id, tune);
            ValidateTxReference();
            if (automatic && !tune) RequireReceive();
            cancellation = session.BeginTransmission(automatic && !tune);
            SetTxControls(false);
            if (tune) await TransmitAsync(context, "", 0, cancellation.Token);
            else
            {
                qsoStarted = DateTime.UtcNow; sentReport = null;
                await RunAuthorizedAsync(context, cancellation.Token);
            }
        }
        catch (OperationCanceledException) { if (!closed) SetTxStatus(new("Cancelled")); }
        catch (Exception ex) { if (!closed) SetTxStatus(new("TxError", ex.Message)); }
        finally
        {
            if (cancellation != null) session.EndTransmission(cancellation);
            if (closed || !q65Cat.Checked) ReleaseDoppler();
            if (!closed) { armedUtc = null; SetTxControls(true); sendingMessage.Text = string.Empty; }
        }
    }

    private void ValidateTxReference()
    {
        if (q65Cat.Checked && SelectedDoppler is (Q65DopplerMode.FullToDx or Q65DopplerMode.OnDxEcho) && string.IsNullOrWhiteSpace(dxGrid.Text))
            throw new InvalidOperationException(T("RequireDxGrid"));
    }

    private LocalQ65Receive RequireReceive()
    {
        if (!session.State.Receiving) StartReceive();
        return session.Receiver is { IsActive: true } receiver ? receiver : throw new InvalidOperationException(T("RequireMonitor"));
    }

    private Ft4DecodedContact? selectedContact;

    private Ft4QsoSequence NewSequence()
    {
        string grid = ctx.Settings.User.Square.Trim().ToUpperInvariant();
        var contact = selectedContact;
        selectedContact = null;
        return Ft4QsoSequence.ForQ65(ctx.Settings.User.Call, grid[..Math.Min(4, grid.Length)],
            dxCall.Text.Trim().ToUpperInvariant(), (int)attempts.Value, contact);
    }

    private async Task RunAuthorizedAsync(TxContext context, CancellationToken token)
    {
        long nextSlot = 0;
        async Task<long> Transmit(string text, long minimum, CancellationToken cancellation)
        {
            long slot = await TransmitAsync(context, text, Math.Max(nextSlot, minimum), cancellation);
            nextSlot = slot + 2;
            return slot;
        }

        while (!token.IsCancellationRequested)
        {
            if (!auto.Checked)
            {
                session.TakeManualControl();
                await Transmit(message.Text.Trim(), nextSlot, token);
                continue;
            }

            // Re-enabling Auto Seq starts a new standard exchange at the next
            // unsubmitted slot; a manually sent message is never treated as
            // evidence for a resumed automatic protocol state.
            session.TakeManualControl();
            var receiver = RequireReceive();
            session.TakeAutomaticControl();
            int epoch = autoEpoch;
            var sequence = NewSequence();
            await RunAutomaticExchangeAsync(sequence, receiver, Transmit, token,
                new(nextSlot, () => auto.Checked && epoch == autoEpoch, UpdateAutomaticMessage));
            if (epoch != autoEpoch) continue;
            if (sequence.Stage == Ft4Exchange.Complete)
            {
                UpdateAutomaticMessage(sequence);
                if (!closed) ShowLogQso();
            }
            if (sequence.Finished) return;
        }
    }

    private async Task RunAutomaticExchangeAsync(Ft4QsoSequence sequence, LocalQ65Receive receiver,
        Func<string, long, CancellationToken, Task<long>> transmit, CancellationToken token, LocalQ65AutoSession.Options options)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
        autoReceiveWait = wait;
        try
        {
            await LocalQ65AutoSession.RunAsync(sequence, (int)attempts.Value,
                new(transmit, (slot, _) => receiver.WaitForSlotAsync(slot, wait.Token),
                    value => { if (!closed) SetTxStatus(value); }), token, options);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && wait.IsCancellationRequested)
        {
            // Auto Seq was toggled. The surrounding authorization loop
            // applies the operator's latest choice at the next safe slot.
        }
        finally { autoReceiveWait = null; }
    }

    private async Task<long> TransmitAsync(TxContext context, string text, long minimum, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        sendingMessage.Text = context.Tune ? T("Tune") : text;
        var request = new LocalQ65Transmit.Request(context.Geometry, text, (float)txHz.Value,
            (float)gain.Value / 100, context.DeviceId, odd.Checked)
        {
            DelayMs = (long)delay.Value, MinimumSlot = minimum, TuneSeconds = context.Tune ? 15 : 0,
            TxFrequency = CaptureTxDoppler(context.Radio, (float)txHz.Value),
            Armed = (utc, _) => Post(() => { armedUtc = utc; SetTxStatus(new("Armed", utc.ToString("HH:mm:ss.fff"))); }),
            PlaybackStarted = () => Post(() => { armedUtc = null; SetTxStatus(new(context.Tune ? "Tuning" : "Transmitting")); })
        };
        var requiredRx = session.State.AutomaticExchangeActive ? session.Receiver : null;
        bool Conflict() => CompetingAudio() || !ReferenceEquals(ctx.CatControl.Tx, context.Radio) ||
            (requiredRx != null && !requiredRx.IsActive && session.AutomaticRequired);
        long slot = await Task.Run(() => LocalQ65Transmit.SendAsync(request, context.Radio, Conflict,
            value => Post(() => { if (value == "PTT OFF confirmed.") SetTxStatus(new("PttOff")); }), token), token);
        if (slot >= 0)
        {
            RecordTransmission(slot, context.Geometry.Seconds, text, request.Hz);
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 3 && int.TryParse(words[2].TrimStart('R'), System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out int sent)) sentReport = sent;
        }
        return slot;
    }

    private void SetTxControls(bool enabled)
    {
        foreach (Control control in new Control[] { mode, period, submode, rxDevice, txDevice,
            dxCall, dxGrid, rfMHz, odd, attempts, start, q65Cat, dopplerMode })
            control.Enabled = enabled;
        send.Text = T(enabled ? "EnableTx" : "HaltTx");
    }
}
