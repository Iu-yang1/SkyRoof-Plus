using SkyRoof.AFC;
using SkyRoof.Orbit.Contracts;

namespace SkyRoof;

public partial class FrequencyWidget
{
    private readonly CheckBox TxAfcCheckbox = new();
    private readonly Dictionary<(string Source,long Slot), EchoReference> echoReferences = new();
    private EchoReference? pendingEcho;
    private double pendingResidual;
    private long appliedSlot = -1;
    private bool synchronizingEcho;
    internal bool CwEchoMeasuring;
    internal bool TxEchoAvailable => !RadioLink.IsTerrestrial &&
        RadioLink.TxCust != null && RadioLink.IsTransponder && RadioLink.HasUplink;
    internal bool TxEchoEnabled => ctx?.Settings.Afc.TxAfcEnabled == true;

    internal bool TryGetEchoCatTxHz(out long hz, out double loHz)
    {
        hz = 0;
        loHz = 0;
        if (!TxEchoAvailable || ctx.CatControl.Tx?.IsRunning != true || IsTxCatTransverterOutOfBand)
            return false;
        double rf = RadioLink.CorrectedUplinkFrequency;
        if (ctx.Settings.Transverter.TxCatOffsetEnabled)
        {
            if (ctx.Settings.Transverter.GetCatBand(rf) is not { } band) return false;
            loHz = band.LoOffset;
        }
        hz = QuantizeCatHz(rf - loHz);
        return hz > 0;
    }

    internal sealed record EchoSignature(string Id, long ManualBase, long RxBase,
        long Calibration, DateTime CalibrationUtc, double Position, double Rit,
        double RxManual, double TxManual, Slicer.Mode RxMode, Slicer.Mode TxMode,
        bool RxDoppler, bool TxDoppler, double RxAfc);
    internal sealed record EchoReference(EchoSignature Signature, long Slot,
        string Message, double ExpectedHz, double Response);

    private EchoSignature? CurrentEchoSignature()
    {
        if (!TxEchoAvailable || RadioLink.Tx is not { } tx || RadioLink.TxCust is not { } cust) return null;
        return new(tx.uuid, cust.UplinkBaseOffset, cust.DownlinkBaseOffset, cust.EchoCalibrationHz,
            cust.EchoCalibrationUtc, cust.TransponderOffset, RadioLink.RitEnabled ? RadioLink.RitOffset : 0,
            RadioLink.DownlinkManualCorrectionEnabled ? RadioLink.DownlinkManualCorrection : 0,
            RadioLink.UplinkManualCorrectionEnabled ? RadioLink.UplinkManualCorrection : 0,
            RadioLink.DownlinkMode, RadioLink.UplinkMode, RadioLink.DownlinkDopplerCorrectionEnabled,
            RadioLink.UplinkDopplerCorrectionEnabled, AfcRxOffset);
    }

    private void InitializeTxAfc()
    {
        RxAfcCheckbox.Width = 70;
        TxAfcCheckbox.SetBounds(RxAfcCheckbox.Left + 72, RxAfcCheckbox.Top, 70, RxAfcCheckbox.Height);
        TxAfcCheckbox.Text = "TX AFC";
        TxAfcCheckbox.Name = "TxAfcCheckbox";
        TxAfcCheckbox.CheckedChanged += (_, _) =>
        {
            if (synchronizingEcho || ctx == null) return;
            ctx.Settings.Afc.TxAfcEnabled = TxAfcCheckbox.Checked;
            if (!TxAfcCheckbox.Checked) ResetEchoReferences();
            ctx.Settings.SaveToFile();
        };
        Controls.Add(TxAfcCheckbox);
        TxAfcCheckbox.BringToFront();
        InitializeWsjtxEcho();
        UplinkFrequencyLabel.DoubleClick += (_, _) => OpenAfcWindow(true);
        UplinkLabel.ContextMenuStrip = contextMenuStrip1;
        contextMenuStrip1.Items.Add("TX AFC", null, (_, _) => OpenAfcWindow(true));
        toolTip1.SetToolTip(TxAfcCheckbox, "Automatic FT4 own-echo calibration; saved correction remains when off.");
    }

    internal void SynchronizeTxAfc()
    {
        synchronizingEcho = true;
        try
        {
            TxAfcCheckbox.Enabled = TxEchoAvailable;
            TxAfcCheckbox.Checked = TxEchoEnabled;
        }
        finally { synchronizingEcho = false; }
    }

    internal EchoReference? CreateEchoReference(long slot, string message, double expectedHz, int axis)
    {
        if (CurrentEchoSignature() is not { } signature || RadioLink.Tx is not { } tx) return null;
        double response = EchoCalibrationMath.Response(tx.invert, axis, RadioLink.DopplerFactor,
            RadioLink.UplinkDopplerCorrectionEnabled);
        return new(signature, slot, NormalizeEchoMessage(message), expectedHz, response);
    }

    private static string NormalizeEchoMessage(string value) =>
        string.Join(" ", value.Replace("<", "").Replace(">", "").ToUpperInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    internal void CaptureFt4Echo(string source, long slot, string message, double audioHz, double? emittedAudioHz = null)
    {
        if (!TxEchoAvailable || !double.IsFinite(audioHz) || audioHz <= 0 || string.IsNullOrWhiteSpace(message)) return;
        if (RadioLink.DownlinkMode is not (Slicer.Mode.USB or Slicer.Mode.USB_D or Slicer.Mode.LSB or Slicer.Mode.LSB_D) ||
            RadioLink.UplinkMode is not (Slicer.Mode.USB or Slicer.Mode.USB_D or Slicer.Mode.LSB or Slicer.Mode.LSB_D))
            return;
        int axis = LsbModes.Contains(RadioLink.DownlinkMode) ? -1 : 1;
        int txAxis = LsbModes.Contains(RadioLink.UplinkMode) ? -1 : 1;
        double expected = EchoCalibrationMath.ExpectedFt4Audio(RadioLink.Tx?.invert == true,
            axis, txAxis, emittedAudioHz ?? audioHz, emittedAudioHz.HasValue ? RadioLink.XitOffset : 0);
        if (expected <= 0 || CreateEchoReference(slot, message, expected, axis) is not { } reference) return;
        foreach (var expired in echoReferences.Keys.Where(x => x.Slot < slot - 8).ToArray())
            echoReferences.Remove(expired);
        var key = (source,slot);
        echoReferences[key] = reference;
    }

    internal void InvalidateFt4Echo(string source, long slot)
    {
        if (echoReferences.Remove((source, slot), out var invalid) && pendingEcho == invalid)
            pendingEcho = null;
    }

    internal bool AcceptFt4Echo(string source, long slot, string message, double audioHz, bool manual = false)
    {
        if ((!manual && !TxEchoEnabled) || CwEchoMeasuring || slot <= appliedSlot ||
            Math.Abs(DateTime.UtcNow.Ticks / 75_000_000 - slot) > 3 ||
            !echoReferences.TryGetValue((source,slot), out var reference) ||
            reference.Message != NormalizeEchoMessage(message)) return false;
        if (!double.IsFinite(audioHz) || audioHz <= 0) return false;
        // Native capture is created before requesting PTT; an actual TX
        // readback in that same slot distinguishes an emitted signal from
        // a scheduled/failed transmission. WSJT-X supplies its own TX status.
        if (source == "native" &&
            ctx.CatControl.Tx?.LastPttOnHardwareReadbackUtc.Ticks / 75_000_000 != slot)
            return false;
        return QueueEchoCorrection(reference, audioHz - reference.ExpectedHz);
    }

    internal DateTime GetCwEchoKeyedEpoch(DateTime armedUtc)
    {
        DateTime readback=ctx.CatControl.Tx?.LastPttOnHardwareReadbackUtc??default;
        return readback>=armedUtc&&readback<=DateTime.UtcNow?readback:DateTime.UtcNow;
    }

    internal bool IsEchoReferenceCurrent(EchoReference reference) =>
        reference.Signature == CurrentEchoSignature();

    internal double FixedCwResidual(EchoReference reference, DateTime sampleUtc,
        double actualTxRfHz, double measuredIfHz)
    {
        if (!IsEchoReferenceCurrent(reference)) return double.NaN;
        var observation = ctx.SdrPasses.ObserveSatellite(RadioLink.Sat, sampleUtc);
        if (observation == null) return double.NaN;
        double factor = observation.RangeRate / global::SkyRoof.RadioLink.SpeedOfLightKmPerSecond;
        double nominal = RadioLinkMath.CorrectUplink(RadioLink.UplinkFrequency,
            RadioLink.UplinkDopplerCorrectionEnabled ? factor : 0, RadioLink.XitOffset,
            RadioLink.UplinkManualCorrectionEnabled ? RadioLink.UplinkManualCorrection : 0);
        return EchoCalibrationMath.RemoveFixedTxError(measuredIfHz - reference.ExpectedHz,
            actualTxRfHz - nominal, reference.Response, factor);
    }

    // Same-epoch nominal RX RF, excluding the volatile AFC correction.
    internal double GetAfcWindowReadback(AfcObservation obs, out double uncertainty)
    {
        if (!AfcCatTimeline.TryWindowReadback(obs.SampleUtc, obs.WindowSeconds, out _, out uncertainty))
            return double.NaN;
        return GetAfcReadbackAt(obs.SampleUtc);
    }

    internal double GetAfcModelRfAt(DateTime utc)
    {
        if (RadioLink.IsTerrestrial) return RadioLink.CorrectedDownlinkFrequency;
        if (!RadioLink.HasDownlink || RadioLink.SatCust == null) return double.NaN;
        double factor = 0;
        if (RadioLink.DownlinkDopplerCorrectionEnabled)
        {
            var observation = ctx.SdrPasses.ObserveSatellite(RadioLink.Sat, utc);
            if (observation == null) return double.NaN;
            factor = observation.RangeRate / global::SkyRoof.RadioLink.SpeedOfLightKmPerSecond;
        }
        return RadioLinkMath.CorrectDownlink(RadioLink.DownlinkFrequency, factor,
            RadioLink.RitEnabled ? RadioLink.RitOffset : 0,
            RadioLink.DownlinkManualCorrectionEnabled ? RadioLink.DownlinkManualCorrection : 0);
    }

    internal bool QueueEchoCorrection(EchoReference reference, double residualHz)
    {
        if (reference.Signature != CurrentEchoSignature() ||
            !EchoCalibrationMath.TryUpdate(reference.Signature.Calibration, residualHz,
                reference.Response, out _)) return false;
        if (pendingEcho != null) return false;
        pendingEcho = reference;
        pendingResidual = residualHz;
        PollEchoCalibration();
        return true;
    }

    private void PollEchoCalibration()
    {
        if (pendingEcho is not { } reference || IsAfcTransmitting) return;
        pendingEcho = null;
        if (reference.Signature != CurrentEchoSignature() ||
            !EchoCalibrationMath.TryUpdate(reference.Signature.Calibration, pendingResidual,
                reference.Response, out long next)) return;
        if (reference.Slot >= 0) appliedSlot = Math.Max(appliedSlot, reference.Slot);
        SetEchoCalibration(next);
        Serilog.Log.Information("TX AFC applied {Hz} Hz, residual {Residual:F1} Hz", next, pendingResidual);
    }

    internal void SetEchoCalibration(long hz)
    {
        if (!TxEchoAvailable || RadioLink.TxCust is not { } target || IsAfcTransmitting) return;
        ResetEchoReferences();
        ctx.Settings.Satellites.SaveEchoCalibration(target, hz, DateTime.UtcNow);
        ctx.Settings.SaveToFile();
        RadioLink.ComputeFrequencies();
        SuppressCatTuneFeedback();
        RadioLinkToRadio();
        RadioLinkToUi();
    }

    internal void SetEchoCalibrationGroup(string group)
    {
        if (!TxEchoAvailable || RadioLink.TxCust is not { } target || IsAfcTransmitting) return;
        ResetEchoReferences();
        target.CalibrationGroupId = string.IsNullOrWhiteSpace(group) ? null : RadioLink.Sat?.sat_id + ":" + group.Trim();
        ctx.Settings.Satellites.LoadEchoCalibration(target);
        ctx.Settings.SaveToFile();
        RadioLink.ComputeFrequencies();
        SuppressCatTuneFeedback();
        RadioLinkToRadio();
        RadioLinkToUi();
    }

    private void ResetEchoReferences()
    {
        echoReferences.Clear();
        pendingEcho = null;
    }
}
