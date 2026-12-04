using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.DirectoryServices;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using VE3NEA;
using SkyRoof.AFC;

namespace SkyRoof
{
  public partial class FrequencyWidget : UserControl
  {
    public Context ctx;
    public RadioLink RadioLink = new();
    private bool Changing;
    private readonly FrequencyEntryForm FrequencyDialog = new();
    private readonly Slicer.Mode[] LsbModes = [Slicer.Mode.LSB, Slicer.Mode.LSB_D];
    private readonly Slicer.Mode[] FmModes = [Slicer.Mode.FM, Slicer.Mode.FM_D];

    // Transverter band the SDR is currently centered on (null when transverter is disabled
    // or no SDR band matches the active RF). Owned by XverterSetSlicerFrequency, which uses it
    // to detect band changes and retune the SDR to the center of the new band.
    private TransverterBand? XverterBand;

    // cached so the Terrestrial/normal toggle does not allocate (and leak) a new font each update
    private readonly Font DownlinkRegularFont, DownlinkBoldFont;
    private readonly ContextMenuStrip PttMenu = new();
    private ToolStripItem? AfcContextMenuItem;
    private long SuppressCatTuneFeedbackUntil;
    public readonly AfcController AfcController = new();
    public readonly AfcCatTimeline AfcCatTimeline = new();
    internal event Action? AfcTargetInvalidated;
    private AfcControlForm? AfcWindow;
    private double lastAfcExpectedRf;
    private double afcCalibrationOffsetHz;
    private bool afcCalibrationActive;
    private bool afcRestorePending;
    private bool updatingRxAfcCheckbox;
    internal bool RxAfcChecked => RxAfcCheckbox.Checked;
    internal double PredictedDownlinkDopplerHz =>
      -RadioLink.DownlinkFrequency * RadioLink.DopplerFactor;
    internal double PredictedRxCatRateHzPerSecond =>
      RadioLink.IsTerrestrial ? 0 : RadioLink.DownlinkDopplerRate;

    // FollowRadio uses the UI-selected terrestrial receive mode or the
    // satellite downlink mode, never an unrelated TX mode.
    internal Slicer.Mode CurrentIfAfRadioMode =>
      RadioLink.IsTerrestrial || RadioLink.TxCust == null
        ? (DownlinkModeCombobox.SelectedItem is Slicer.Mode selected
            ? selected : Slicer.Mode.USB)
        : RadioLink.DownlinkMode;

    internal AfcSignalMode CurrentAfcMode =>
      (RadioLink.IsTerrestrial || RadioLink.TxCust == null
        ? (DownlinkModeCombobox.SelectedItem is Slicer.Mode selected ? selected : Slicer.Mode.FM)
        : RadioLink.DownlinkMode) switch
    {
      Slicer.Mode.FM or Slicer.Mode.FM_D => AfcSignalMode.FM,
      Slicer.Mode.CW => AfcSignalMode.CW,
      _ when ctx?.Settings.Afc.Ft4SyncEnabled == true => AfcSignalMode.FT4,
      _ => AfcSignalMode.SSB
    };

    internal bool IsAfcTransmitting =>
      ctx?.CatControl.Rx?.Ptt == true || ctx?.CatControl.Tx?.Ptt == true;

    internal double GetAfcRxReadbackRf()
    {
      double freq = ctx?.CatControl.Rx?.LastReadRxFrequency ?? 0;
      if (freq <= 0) return double.NaN;
      if (ctx!.Settings.Transverter.RxCatOffsetEnabled)
      {
        var band = ctx.Settings.Transverter.GetCatBand(
          RadioLink.CorrectedDownlinkFrequency);
        if (band == null) return double.NaN;
        freq += band.LoOffset;
      }
      return freq;
    }

    internal void RecordAfcCatReadback(long catHz, DateTime utc)
    {
      AfcCatTimeline.RecordReadback(catHz, utc);
    }

    internal bool TryGetAfcLatestReadbackAge(out double ageSeconds)
    {
      return AfcCatTimeline.TryLatestReadback(DateTime.UtcNow, out _,
        out ageSeconds);
    }

    internal bool IsAfcProbeReadbackConfirmedAt(DateTime sampleUtc,
      DateTime phaseStartedUtc)
    {
      return AfcCatTimeline.TryAttributedReadbackAt(
        sampleUtc, AfcCatWriteSource.Calibration, out _,
        notBeforeUtc: phaseStartedUtc);
    }

    internal bool IsAfcReadbackConfirmedAt(DateTime sampleUtc)
    {
      return AfcCatTimeline.TryAttributedReadbackAt(
        sampleUtc, AfcCatWriteSource.Afc, out _);
    }

    internal double GetAfcReadbackAt(DateTime sampleUtc)
    {
      if (!AfcCatTimeline.TryReadbackAt(sampleUtc, out long catHz))
        return double.NaN;
      double value = catHz;
      if (ctx.Settings.Transverter.RxCatOffsetEnabled)
      {
        var band = ctx.Settings.Transverter.GetCatBand(
          RadioLink.CorrectedDownlinkFrequency);
        if (band == null) return double.NaN;
        value += band.LoOffset;
      }
      return value;
    }

    private void InvalidateAfcTarget(string reason)
    {
      ResetEchoReferences();
      AfcController.Reset(reason);
      AfcTargetInvalidated?.Invoke();
      // Only clear chronology after restoring the temporary RX probe.
      AfcCatTimeline.Clear();
    }

    /// <summary>
    /// Calibration is a temporary layer added after the satellite Doppler
    /// model. The normal CAT writer still owns all frequency commands.
    /// Never apply an AFC probe to TX or persist it as a manual correction.
    /// </summary>
    internal void SetAfcCalibrationOffsetHz(double offset, bool active)
    {
      // Upper bound must accommodate the 150-Hz FM polarity probe.
      // Still much smaller than the user-configured AFC servo limit.
      if (!double.IsFinite(offset) || Math.Abs(offset) > 250) return;
      bool changed = Math.Abs(afcCalibrationOffsetHz - offset) >= .5;
      afcCalibrationOffsetHz = offset;
      afcCalibrationActive = active;
      if (changed) afcRestorePending = true;
      FlushAfcCalibrationRestoreIfSafe();
    }

    /// <summary>
    /// A PTT edge or stalled IF stream may cancel the probe without any
    /// subsequent IF callback. Keep restoring RX on the main UI clock
    /// until CAT is available and the transmitter is unkeyed.
    /// </summary>
    internal void FlushAfcCalibrationRestoreIfSafe()
    {
      if (!afcRestorePending || ctx == null ||
          ctx.CatControl.Rx == null || !RadioLink.HasDownlink ||
          IsAfcTransmitting) return;
      SendCatRxFrequency(RadioLink.CorrectedDownlinkFrequency + AfcRxOffset,
        AfcCatWriteSource.Calibration);
      if (ctx.Settings.Transverter.SdrOffsetEnabled)
        XverterSetSlicerFrequency();
      else SetSlicerFrequency();
      afcRestorePending = false;
    }

    internal void ApplyAfcRxCorrection()
    {
      if (CwEchoMeasuring || ctx == null || ctx.Settings.Afc.Enabled != true ||
          !RadioLink.HasDownlink || IsAfcTransmitting) return;
      if (AfcController.Snapshot.Control != AfcControlMode.Auto) return;
      double target = RadioLink.CorrectedDownlinkFrequency + AfcCatRxOffset;
      // Local SDR uses the latest residual immediately; CAT quantization
      // and command deduplication are a separate hardware output path.
      if (ctx.Settings.Transverter.SdrOffsetEnabled)
        XverterSetSlicerFrequency();
      else SetSlicerFrequency();
      if (ctx.CatControl.Rx == null || Math.Abs(target - lastAfcExpectedRf) < 1) return;
      SendCatRxFrequency(target, afcCalibrationActive
        ? AfcCatWriteSource.Calibration : AfcCatWriteSource.Afc);
    }

    private double AfcCatRxOffset => (ctx?.Settings.Afc.Enabled == true
      ? AfcController.GetRxCorrectionAt(DateTime.UtcNow,AfcCatTimeline.EstimatedLatencySeconds,
          IsAfcTransmitting || CwEchoMeasuring) : 0) + afcCalibrationOffsetHz;

    private double AfcRxOffset => (ctx?.Settings.Afc.Enabled == true
      ? AfcController.GetRxCorrection(IsAfcTransmitting || CwEchoMeasuring) : 0) +
        afcCalibrationOffsetHz;

    private void OpenAfcWindow(bool tx = false)
    {
      if (ctx == null) return;
      if (AfcWindow == null || AfcWindow.IsDisposed)
      {
        AfcWindow = new AfcControlForm(ctx, this);
        AfcWindow.FormClosed += (_, _) => AfcWindow = null;
      }
      AfcWindow.SelectEchoPage(tx);
      if (!AfcWindow.Visible) AfcWindow.Show(ctx.Presentation.Owner);
      else AfcWindow.Activate();
    }

    /// <summary>Synchronize the strip with changes made inside AFC console.</summary>
    internal void UpdateRxAfcCheckbox(bool enabled)
    {
      if (RxAfcCheckbox.IsDisposed) return;
      updatingRxAfcCheckbox = true;
      try { RxAfcCheckbox.Checked = enabled; }
      finally { updatingRxAfcCheckbox = false; }
    }

    private void RxAfcCheckbox_CheckedChanged(object? sender, EventArgs e)
    {
      if (updatingRxAfcCheckbox || Changing || ctx == null) return;
      if (RxAfcCheckbox.Checked)
      {
        if (!RadioLink.HasDownlink || ctx.CatControl.Rx == null)
        {
          UpdateRxAfcCheckbox(false);
          return;
        }
        // Keep the IF capture running with no visible dialog. Force the
        // hidden WinForms handle so DSP BeginInvoke is still serviced.
        if (AfcWindow == null || AfcWindow.IsDisposed)
        {
          AfcWindow = new AfcControlForm(ctx, this);
          AfcWindow.Owner = ctx.Presentation.Owner; // Close hidden IF capture with the app.
          AfcWindow.FormClosed += (_, _) => AfcWindow = null;
          _ = AfcWindow.Handle;
        }
        if (!AfcWindow.SetAutomaticTracking(true))
        {
          UpdateRxAfcCheckbox(false);
          if (!AfcWindow.Visible) AfcWindow.Close();
        }
      }
      else
        AfcWindow?.SetAutomaticTracking(false);
    }

    public FrequencyWidget()
    {
      InitializeComponent();
      InitializeTxAfc();
      DownlinkRegularFont = DownlinkLabel.Font;
      DownlinkBoldFont = new Font(DownlinkLabel.Font, FontStyle.Bold);
      Changing = true;
      DownlinkModeCombobox.DataSource = Enum.GetValues(typeof(Slicer.Mode));
      UplinkModeCombobox.DataSource = Enum.GetValues(typeof(Slicer.Mode));
      DownlinkModeCombobox.SelectedIndex = 0;
      UplinkModeCombobox.SelectedIndex = 0;
      Changing = false;
      // The ruler is intentionally not constrained by the old ±25 kHz manual/RIT UI range.
      // Keep the numeric controls broad enough to display any practical tuning position.
      const decimal WideTuningLimitKhz = 2000000m;
      RitSpinner.Minimum = -WideTuningLimitKhz;
      RitSpinner.Maximum = WideTuningLimitKhz;
      DownlinkManualSpinner.Minimum = -WideTuningLimitKhz;
      DownlinkManualSpinner.Maximum = WideTuningLimitKhz;
      UplinkManualSpinner.Minimum = -WideTuningLimitKhz;
      UplinkManualSpinner.Maximum = WideTuningLimitKhz;

      BuildCtcssMenu();
      BuildPttMenu();
      // Preserve the existing nominal/corrected frequency popup shared by
      // both RX and TX labels, then append AFC as an additional command.
      contextMenuStrip1.Items.Add(new ToolStripSeparator());
      AfcContextMenuItem = contextMenuStrip1.Items.Add(
        UiLocalizationService.Get("FrequencyWidget.AfcMenu"), null,
        (_, _) => OpenAfcWindow());
      DownlinkLabel.ContextMenuStrip = contextMenuStrip1;
      DownlinkFrequencyLabel.DoubleClick += (_, _) => OpenAfcWindow();
      toolTip1.SetToolTip(RxAfcCheckbox,
        UiLocalizationService.Get("FrequencyWidget.AfcHint"));
    }

    internal void AttachTransmitButton(Control host)
    {
      if (TxBtn.Parent != host)
      {
        TxBtn.Parent?.Controls.Remove(TxBtn);
        host.Controls.Add(TxBtn);
      }

      TxBtn.Dock = DockStyle.Fill;
      TxBtn.Margin = Padding.Empty;

      // The old dedicated arrow button duplicated the CTCSS menu and consumed
      // scarce frequency-widget space. CTCSS is available again from the
      // transmit button's right-click menu.
      CtcssBtn.Visible = false;
    }

    internal string GetBandName(bool uplink)
    {
      var freq = uplink ? RadioLink.CorrectedUplinkFrequency : RadioLink.CorrectedDownlinkFrequency;
      if (SatnogsDbTransmitter.IsUhfFrequency(freq))
        return "70cm";
      else if (SatnogsDbTransmitter.IsVhfFrequency(freq))
        return "2m";
      else
        return string.Empty;
    }




    //----------------------------------------------------------------------------------------------
    //                                 set from outside
    //----------------------------------------------------------------------------------------------
    public void SetTransmitter(bool returnToBase = false)
    {
      InvalidateAfcTarget("Satellite or transmitter changed");
      // Tracking-only ephemeris objects (Moon/Sun/Venus) intentionally do not
      // own radio frequencies. Selecting one must leave the current rig state.
      if (ctx.SatelliteSelector.SelectedTransmitter == null)
      {
        ctx.RotatorControl.SetSatellite(
          ctx.SatelliteSelector.SelectedSatellite);
        UpdateTxButton();
        return;
      }

      SettingsToRadioLink(false);
      if (returnToBase)
      {
        SuppressCatTuneFeedback();
        RadioLink.ReturnToBaseTuningPosition();
      }
      RadioLinkToUi();
      ctx.CatControl.ApplyTune();
      ctx.RotatorControl.SetSatellite(ctx.SatelliteSelector.SelectedSatellite);
      RadioLinkToRadio();

      // Reassert the saved TX CTCSS once the new frequency/mode pair has been written.
      // On IC-9700 Duplex/SAT, SkyCAT may swap Main/Sub while resolving a cross-band
      // frequency conflict; the final CTCSS write must therefore happen after that tune.
      ctx.CatControl.Tx?.RequestCtcssReassertAfterTune();

      UpdateTxButton();
    }

    public void SetTerrestrialFrequency(double frequency)
    {
      SettingsToRadioLink(true, frequency);
      RadioLinkToUi();
      ctx.CatControl.ApplyTune();
      ctx.RotatorControl.SetSatellite(null);
      RadioLinkToRadio();
      UpdateTxButton();
      // the telemetry panel decodes terrestrial signals from manually entered parameters, so it must learn
      // that the radio has moved: nothing else tells it, and the tuned frequency is the pass identity there
      ctx.TelemetryPanel?.SetTransmitter();
    }

    internal void SetDownlinkBaseFrequency(double frequency)
    {
      if (RadioLink.IsTerrestrial ||
          !RadioLink.HasDownlink ||
          RadioLink.TxCust == null)
        return;
      RadioLink.SetDownlinkBaseFrequency(frequency);
      ctx.Settings.SaveToFile();
      ctx.WaterfallPanel?.RefreshFrequencyLabels();
      RadioLinkToRadio();
      RadioLinkToUi();
    }

    internal void SetUplinkBaseFrequency(double frequency)
    {
      if (!RadioLink.HasUplink || RadioLink.TxCust == null) return;
      ResetEchoReferences();
      RadioLink.SetUplinkBaseFrequency(frequency);
      ctx.Settings.SaveToFile();
      RadioLinkToRadio();
      RadioLinkToUi();
    }

    internal void SetTransponderOffset(SatnogsDbTransmitter transponder, double offset)
    {
      // Selecting a new transmitter normally resets tuning to Base. A waterfall click carries an
      // explicit target offset, so select first and apply that target after the selection event.
      if (transponder != RadioLink.Tx)
        ctx.SatelliteSelector.SetSelectedTransmitter(transponder);

      var transponderCust =
        ctx.Settings.Satellites.GetOrCreateTransmitterCustomization(transponder);
      transponderCust.TransponderOffset = offset;

      if (transponder == RadioLink.Tx)
        SetTransmitter(returnToBase: false);
    }

    internal void IncrementDownlinkFrequency(int delta)
    {
      IncrementDownlinkFrequencyCore(delta, false);
    }

    internal void IncrementDownlinkFrequencyLive(int delta)
    {
      IncrementDownlinkFrequencyCore(delta, true);
    }

    internal void CompleteDownlinkTuning()
    {
      // Continuous spectrum gestures may update persistent transponder/manual
      // corrections many times per second. Persist once at gesture completion
      // instead of writing the settings file on every drag sample.
      ctx.Settings.SaveToFile();
      RadioLinkToUi();
    }

    internal bool TuneDownlinkToFrequency(
      double targetFrequency,
      bool useRit,
      bool lightweightUi)
    {
      if (!double.IsFinite(
            targetFrequency))
        return false;

      TransverterSettings transverter =
        ctx.Settings.Transverter;

      if (transverter.RxCatOffsetEnabled)
      {
        TransverterBand? currentBand =
          transverter.GetCatBand(
            RadioLink.CorrectedDownlinkFrequency);
        TransverterBand? targetBand =
          transverter.GetCatBand(
            targetFrequency);

        // The IC-9700 scope is showing the current CAT/IF domain. Crossing into
        // a different LO mapping from that same visual axis is ambiguous and can
        // otherwise leave the model tuned while CAT correctly refuses the write.
        if (currentBand == null ||
            targetBand == null ||
            currentBand.LoOffset !=
              targetBand.LoOffset)
          return false;
      }

      if (!RadioLink.SetCorrectedDownlinkFrequency(
            targetFrequency,
            useRit))
        return false;

      // CAT polling reads before writes. Ignore the old dial readback while
      // the spectrum gesture is actively driving the new RX target.
      SuppressCatTuneFeedback();
      RadioLinkToRadio();

      if (lightweightUi)
        FrequenciesToUi();
      else
        RadioLinkToUi();

      return true;
    }

    internal void ReturnToBaseTuningPosition()
    {
      if (RadioLink.IsTerrestrial) return;

      // CAT polling reads before writes. Ignore stale dial feedback briefly so the radio's old
      // frequency cannot be interpreted as a fresh manual tune immediately after the reset.
      SuppressCatTuneFeedback();
      RadioLink.ReturnToBaseTuningPosition();
      ctx.Settings.SaveToFile();
      RadioLinkToRadio();
      RadioLinkToUi();
    }

    private void IncrementDownlinkFrequencyCore(int delta, bool lightweightUi)
    {
      // Ctrl-mousewheel/drag enables RIT.
      RadioLink.RitEnabled = ModifierKeys.HasFlag(Keys.Control);
      RadioLink.IncrementDownlinkFrequency(delta);
      RadioLinkToRadio();

      // During a continuous ruler drag, avoid expensive waterfall redraws and repeatedly
      // reassigning every toolbar control. The full sync runs once when the gesture ends.
      if (lightweightUi)
        FrequenciesToUi();
      else
        RadioLinkToUi();
    }

    internal double GetDraggableFrequency()
    {
      return RadioLink.GetDraggableFrequency();
    }

    internal void SetDraggableFrequency(double freq)
    {
      RadioLink.SetDraggableFrequency(freq);
      RadioLinkToRadio();
      RadioLinkToUi();
    }

    internal void ClockTick()
    {
      PollEchoCalibration();
      FlushAfcCalibrationRestoreIfSafe();
      if (RadioLink.IsTerrestrial) return;
      RadioLink.ObserveSatellite(ctx.SdrPasses);
      RadioLink.ComputeFrequencies();
      RadioLinkToRadio();
      FrequenciesToUi();
    }

    internal void RxTuned()
    {
      if (!RadioLink.HasDownlink)
        return;

      if (IsCatTuneFeedbackSuppressed())
      {
        RadioLinkToRadio();
        return;
      }

      double catRf = GetAfcRxReadbackRf();
      if (!double.IsFinite(catRf)) return;
      // CAT engine only raises RxTuned for a read that differs from both
      // last written RX and TX. A queued own-write can be late; distinguish
      // sources rather than assuming any unexplained readback is a dial turn.
      if (AfcCatTimeline.ExpectedWriteSource(
            ctx.CatControl.Rx!.LastReadRxFrequency, DateTime.UtcNow)
            is AfcCatWriteSource.Afc or AfcCatWriteSource.SatelliteModel
              or AfcCatWriteSource.Calibration)
        return;
      double preTuneTarget = RadioLink.CorrectedDownlinkFrequency + AfcRxOffset;
      int delta = (int)Math.Round(catRf - preTuneTarget);
      if (delta == 0) return;
      AfcController.OnUserTune();
      AfcWindow?.AbortPolarityCalibration();
      RadioLink.IncrementDownlinkFrequency(delta);
      RadioLinkToRadio();
      BeginInvoke(RadioLinkToUi);
    }

    internal void TxTuned()
    {
      if (IsCatTuneFeedbackSuppressed())
      {
        RadioLinkToRadio();
        return;
      }

      // when FT4 XIT is on, ignore dial knob
      if (RadioLink.XitOffset != 0) return;

      int delta = (int)(ctx.CatControl.Tx!.LastReadTxFrequency - RadioLink.CorrectedUplinkFrequency);
      RadioLink.IncrementUplinkFrequency(delta);
      RadioLinkToRadio();
      BeginInvoke(RadioLinkToUi);
    }

    private void SuppressCatTuneFeedback()
    {
      SuppressCatTuneFeedbackUntil = Environment.TickCount64 + 1500;
    }

    private bool IsCatTuneFeedbackSuppressed()
    {
      return Environment.TickCount64 < SuppressCatTuneFeedbackUntil;
    }

    internal void ToggleRit()
    {
      RadioLink.RitEnabled = !RadioLink.RitEnabled;
      RadioLink.ComputeFrequencies();
      RadioLinkToRadio();
      RadioLinkToUi();
    }

    internal void SetRitFrequency(double frequency)
    {
      var currentFrequency = RadioLink.CorrectedDownlinkFrequency;
      if (RadioLink.RitEnabled) currentFrequency -= RadioLink.RitOffset;
      var delta = frequency - currentFrequency;

      RadioLink.RitEnabled = true;
      RadioLink.RitOffset = delta;
      RadioLink.ComputeFrequencies();

      RadioLinkToRadio();
      RadioLinkToUi();
    }

    internal void SetPtt(bool ptt)
    {
      if (ctx.CatControl.Tx == null) return;

      ctx.CatControl.Tx.SetPtt(ptt);
      UpdateTxButton();
    }

    internal void ReleaseApplicationPtt()
    {
      ctx.CatControl.Tx?.ReleaseApplicationPtt();
      UpdateTxButton();
    }

    // from FT4 self-decode
    internal void AdjustUplinkOffset(double error)
    {
      bool invert = RadioLink.Tx?.invert == true ^ LsbModes.Contains(RadioLink.DownlinkMode); 
      RadioLink.UplinkManualCorrection -= RadioLink.Tx?.invert == true ? -error : error;
      RadioLink.ComputeFrequencies();
      RadioLinkToRadio();
      FrequenciesToUi();
    }

    // FT4 XIT
    internal void SetXit(double xit)
    {
      // XIT moves the TX RF dial in the uplink sideband direction,
      // not the transponder inversion direction (RX may also be LSB).
      RadioLink.XitOffset = LsbModes.Contains(RadioLink.UplinkMode) ? -xit : xit;
      RadioLink.ComputeFrequencies();
      RadioLinkToRadio();
      FrequenciesToUi();
    }





    //----------------------------------------------------------------------------------------------
    //                                     internal set
    //----------------------------------------------------------------------------------------------
    public void SettingsToRadioLink(bool isTerrestrial, double? frequency = null)
    {
      InvalidateAfcTarget("Frequency model changed");
      RadioLink.IsTerrestrial = isTerrestrial;
      if (isTerrestrial) RadioLink.DownlinkFrequency = frequency!.Value;

      RadioLink.RitEnabled = false;
      RadioLink.RitOffset = 0;

      if (!isTerrestrial)
      {
        SatnogsDbTransmitter? selectedTx =
          ctx.SatelliteSelector.SelectedTransmitter;
        if (selectedTx == null)
          return;

        RadioLink.Sat = ctx.SatelliteSelector.SelectedSatellite;
        RadioLink.Tx = selectedTx;
        RadioLink.SatCust = ctx.Settings.Satellites.SatelliteCustomizations.GetOrCreate(RadioLink.Sat.sat_id);
        RadioLink.TxCust = ctx.Settings.Satellites.GetOrCreateTransmitterCustomization(selectedTx);
        ctx.Settings.Satellites.LoadEchoCalibration(RadioLink.TxCust);
        RadioLink.ObserveSatellite(ctx.SdrPasses);
        isTerrestrial = RadioLink.IsTerrestrial; 
      }

      if (!isTerrestrial)
      {
        RadioLink.DownlinkDopplerCorrectionEnabled = true;
        RadioLink.DownlinkManualCorrectionEnabled = true;
        RadioLink.UplinkDopplerCorrectionEnabled = true;
        RadioLink.UplinkManualCorrectionEnabled = true;
      }

      RadioLink.ComputeFrequencies();
    }

    private void RadioLinkToRadio()
    {
      // An uplink-only local record must not disturb the receive side. Only
      // touch the slicer/RX CAT path when a real downlink exists.
      if (RadioLink.HasDownlink)
      {
        if (ctx.Slicer != null)
          ctx.Slicer.NewMode = RadioLink.DownlinkMode;
        ctx.CatControl.Rx?.SetRxMode(
          RadioLink.DownlinkMode);

        if (ctx.Settings.Transverter.SdrOffsetEnabled)
          XverterSetSlicerFrequency();
        else
          SetSlicerFrequency();

        if (ctx.CatControl.Rx != null)
          SendCatRxFrequency(
            RadioLink.CorrectedDownlinkFrequency + AfcCatRxOffset,
            afcCalibrationActive ? AfcCatWriteSource.Calibration :
            ctx.Settings.Afc.Enabled &&
              AfcController.Snapshot.Control == AfcControlMode.Auto &&
              Math.Abs(AfcRxOffset) > 0.5
                ? AfcCatWriteSource.Afc
                : AfcCatWriteSource.SatelliteModel);
      }

      if (RadioLink.CorrectedUplinkFrequency != 0 &&
          ctx.CwTransmit?.TxCatWritesFrozen != true)
      {
        ctx.CatControl.Tx?.SetTxMode(
          RadioLink.UplinkMode);
        ctx.CatControl.Tx?.SetCtcssTone(
          RadioLink.CtcssTone,
          RadioLink.CtcssEnabled);

        if (ctx.CatControl.Tx != null)
          SendCatTxFrequency(
            RadioLink.CorrectedUplinkFrequency);
      }

      // refresh the LED labels so the yellow "no matching CAT band" state tracks the active RF
      var transverter = ctx.Settings.Transverter;
      if (transverter.RxCatOffsetEnabled || transverter.TxCatOffsetEnabled)
        ctx.PresentationOrNull?.ShowCatStatus();
    }

    private long QuantizeCatHz(double frequencyHz) =>
      CatControlEngine.QuantizeCatFrequency(
        frequencyHz,
        ctx.Settings.Cat.TuningStep,
        ctx.Settings.Cat.MicrowaveTuningStep);

    private void SendCatRxFrequency(double rxRf,
      AfcCatWriteSource source = AfcCatWriteSource.SatelliteModel)
    {
      var transverter = ctx.Settings.Transverter;
      double catFrequency = rxRf;
      if (transverter.RxCatOffsetEnabled)
      {
        var band = transverter.GetCatBand(rxRf);
        if (band == null)
        {
          Serilog.Log.Warning(
            "RX CAT transverter offset enabled but no CAT band matches RF {RfHz:n0} Hz — skipping CAT command",
            rxRf);
          return;
        }

        catFrequency -= band.LoOffset;
      }

      long catHz = QuantizeCatHz(catFrequency);
      AfcCatTimeline.RecordRequest(catHz, DateTime.UtcNow, source);
      lastAfcExpectedRf = rxRf;
      ctx.CatControl.Rx?.SetRxFrequency(catHz);
    }

    private void SendCatTxFrequency(double txRf)
    {
      var transverter = ctx.Settings.Transverter;
      double catFrequency = txRf;
      if (transverter.TxCatOffsetEnabled)
      {
        var band = transverter.GetCatBand(txRf);
        if (band == null)
        {
          Serilog.Log.Warning(
            "TX CAT transverter offset enabled but no CAT band matches RF {RfHz:n0} Hz — skipping CAT command",
            txRf);
          return;
        }

        catFrequency -= band.LoOffset;
      }

      ctx.CatControl.Tx?.SetTxFrequency(QuantizeCatHz(catFrequency));
    }

    // True when RX CAT transverter offset is enabled but the current downlink RF falls outside
    // every configured CAT band — no CAT frequency is being sent in this state.
    public bool IsRxCatTransverterOutOfBand =>
      RadioLink.HasDownlink &&
      ctx.Settings.Transverter.RxCatOffsetEnabled &&
      ctx.Settings.Transverter.GetCatBand(RadioLink.CorrectedDownlinkFrequency) == null;

    // True when TX CAT transverter offset is enabled but the current uplink RF falls outside
    // every configured CAT band — no CAT frequency is being sent in this state.
    public bool IsTxCatTransverterOutOfBand =>
      RadioLink.CorrectedUplinkFrequency > 0 &&
      ctx.Settings.Transverter.TxCatOffsetEnabled &&
      ctx.Settings.Transverter.GetCatBand(RadioLink.CorrectedUplinkFrequency) == null;

    public string GetRxCatTransverterOutOfBandMessage() =>
      $"RX CAT transverter offset is enabled, but no CAT transverter band covers the downlink frequency ({RadioLink.CorrectedDownlinkFrequency:n0} Hz). No frequency is being sent to the radio.";

    public string GetTxCatTransverterOutOfBandMessage() =>
      $"TX CAT transverter offset is enabled, but no CAT transverter band covers the uplink frequency ({RadioLink.CorrectedUplinkFrequency:n0} Hz). No frequency is being sent to the radio.";

    private double AfcSlicerRate()
    {
      double rate = RadioLink.IsTerrestrial ? 0 : RadioLink.DownlinkDopplerRate;
      var snapshot = AfcController.Snapshot;
      if (ctx.Settings.Afc.Enabled && snapshot.Control == AfcControlMode.Auto &&
          snapshot.State == AfcLockState.Locked && !IsAfcTransmitting && !CwEchoMeasuring &&
          double.IsFinite(snapshot.ResidualRateHzPerSecond))
        rate += snapshot.ResidualRateHzPerSecond;
      return rate;
    }

    private void SetSlicerFrequency()
    {
      if (ctx.Sdr?.Enabled != true) return;

      double bandwidth = ctx.Sdr.Info.MaxBandwidth;
      double low = ctx.Sdr.Frequency - bandwidth / 2;
      double high = ctx.Sdr.Frequency + bandwidth / 2;

      double targetFrequency = RadioLink.CorrectedDownlinkFrequency + AfcRxOffset;

      if (targetFrequency < low || targetFrequency > high)
        if (ctx.Sdr.IsFrequencySupported(targetFrequency))
        {
          BringToPassband(targetFrequency);
          ctx.WaterfallPanel?.SetCenterFrequency(ctx.Sdr.Info.Frequency);
        }
        else
          return;

      low = ctx.Sdr.Frequency - bandwidth / 2;
      high = ctx.Sdr.Frequency + bandwidth / 2;

      if (targetFrequency >= low && targetFrequency <= high)
        if (ctx.Slicer?.Enabled == true)
        {
          // terrestrial has no doppler ramp; otherwise extrapolate at the last estimated rate
          double rate = AfcSlicerRate();
          ctx.Slicer.SetOffset(targetFrequency - ctx.Sdr.Frequency, rate);
        }
    }

    private bool BringToPassband(double frequency)
    {
      double bandWing = SdrConst.MAX_BANDWIDTH / 2;
      double sdrWing = ctx.Sdr!.Info.MaxBandwidth / 2;

      bool uhf = frequency >= SdrConst.UHF_CENTER_FREQUENCY - bandWing &&
        frequency <= SdrConst.UHF_CENTER_FREQUENCY + bandWing;

      if (uhf)
      {
        double minCenter = SdrConst.UHF_CENTER_FREQUENCY - bandWing + sdrWing;
        double maxCenter = SdrConst.UHF_CENTER_FREQUENCY + bandWing - sdrWing;
        frequency = Math.Max(minCenter, Math.Min(maxCenter, frequency));
      }

      bool vhf = frequency >= SdrConst.VHF_CENTER_FREQUENCY - bandWing &&
        frequency <= SdrConst.VHF_CENTER_FREQUENCY + bandWing;

      if (vhf)
      {
        double minCenter = SdrConst.VHF_CENTER_FREQUENCY - bandWing + sdrWing;
        double maxCenter = SdrConst.VHF_CENTER_FREQUENCY + bandWing - sdrWing;
        frequency = Math.Max(minCenter, Math.Min(maxCenter, frequency));
      }

      if (ctx.Sdr.IsFrequencySupported(frequency))
      {
        ctx.Sdr.Frequency = frequency;
        return true;
      }
      else return false;
    }




    //----------------------------------------------------------------------------------------------
    //                                       transverter
    //----------------------------------------------------------------------------------------------
    // Slicer tuning when a transverter feeds the SDR: the SDR is tuned to the IF, which is the
    // RF minus the LO offset of the transverter band. When no band covers the RF, no offset
    // applies and the no-transverter code does the tuning.
    private void XverterSetSlicerFrequency()
    {
      if (ctx.Sdr?.Enabled != true) return;

      double rfFrequency = RadioLink.CorrectedDownlinkFrequency + AfcRxOffset;
      var band = ctx.Settings.Transverter.GetSdrBand(rfFrequency);

      if (band == null)
      {
        XverterBand = null;
        SetSlicerFrequency();
        return;
      }

      var prevBand = XverterBand;
      XverterBand = band;

      double bandwidth = ctx.Sdr.Info.MaxBandwidth;
      double ifFrequency = rfFrequency - band.LoOffset;
      double bandIfLow = band.RfLow - band.LoOffset;
      double bandIfHigh = band.RfHigh - band.LoOffset;

      // on first activation or band crossing, retune the SDR to the IF center of the new band
      // so that the entire IF band is in view (when bandwidth allows)
      if (band != prevBand)
      {
        double ifCenter = (bandIfLow + bandIfHigh) / 2;
        if (ctx.Sdr.IsFrequencySupported(ifCenter))
        {
          ctx.Sdr.Frequency = ifCenter;
          ctx.WaterfallPanel?.SetCenterFrequency(GetSdrRfCenter());
        }
      }

      double low = ctx.Sdr.Frequency - bandwidth / 2;
      double high = ctx.Sdr.Frequency + bandwidth / 2;

      if (ifFrequency < low || ifFrequency > high)
        if (ctx.Sdr.IsFrequencySupported(ifFrequency))
        {
          XverterBringToPassband(ifFrequency, band);
          ctx.WaterfallPanel?.SetCenterFrequency(GetSdrRfCenter());
        }
        else
          return;

      low = ctx.Sdr.Frequency - bandwidth / 2;
      high = ctx.Sdr.Frequency + bandwidth / 2;

      if (ifFrequency >= low && ifFrequency <= high)
        if (ctx.Slicer?.Enabled == true)
        {
          // terrestrial has no doppler ramp; otherwise extrapolate at the last estimated rate
          double rate = AfcSlicerRate();
          ctx.Slicer.SetOffset(ifFrequency - ctx.Sdr.Frequency, rate);
        }
    }

    private bool XverterBringToPassband(double ifFrequency, TransverterBand band)
    {
      double sdrWing = ctx.Sdr!.Info.MaxBandwidth / 2;
      double bandIfLow = band.RfLow - band.LoOffset;
      double bandIfHigh = band.RfHigh - band.LoOffset;

      // constrain the new SDR center so that the passband stays within the transverter band
      if (bandIfHigh - bandIfLow >= 2 * sdrWing)
      {
        double minCenter = bandIfLow + sdrWing;
        double maxCenter = bandIfHigh - sdrWing;
        ifFrequency = Math.Max(minCenter, Math.Min(maxCenter, ifFrequency));
      }

      if (ctx.Sdr.IsFrequencySupported(ifFrequency))
      {
        ctx.Sdr.Frequency = ifFrequency;
        return true;
      }
      else return false;
    }

    // Returns the RF center frequency of the SDR.
    // When the transverter is active on a band, adds the LO offset back to the SDR's IF center
    // so callers see the displayed RF (e.g., for waterfall scale and ham-band detection).
    public double GetSdrRfCenter()
    {
      if (ctx?.Sdr == null) return 0;

      var xverter = ctx.Settings.Transverter;
      if (!xverter.SdrOffsetEnabled) return ctx.Sdr.Info.Frequency;

      var band = xverter.GetSdrBand(RadioLink.CorrectedDownlinkFrequency);
      return ctx.Sdr.Info.Frequency + (band?.LoOffset ?? 0);
    }





    //----------------------------------------------------------------------------------------------
    //                                settings to/from UI
    //----------------------------------------------------------------------------------------------
    internal void RefreshLocalizedUi()
    {
      // Display-only refresh: do not retune, reconnect, change PTT or reset
      // Doppler/manual-correction settings on a language change.
      DownlinkLabel.Text = UiLocalizationService.Get(
        RadioLink.IsTerrestrial ? "FrequencyWidget.Terrestrial"
        : !RadioLink.HasDownlink ? "FrequencyWidget.NoDownlink"
        : "FrequencyWidget.Downlink");
      UplinkLabel.Text = UiLocalizationService.Get(
        RadioLink.HasUplink ? "FrequencyWidget.Uplink" : "FrequencyWidget.NoUplink");
      if (AfcContextMenuItem != null)
        AfcContextMenuItem.Text = UiLocalizationService.Get("FrequencyWidget.AfcMenu");
      UiLocalizationService.ApplyToolStripItems(CtcssMenu.Items, nameof(FrequencyWidget));
      toolTip1.SetToolTip(RxAfcCheckbox,
        UiLocalizationService.Get("FrequencyWidget.AfcHint"));
      if (ctx == null) return;
      toolTip1.SetToolTip(DownlinkFrequencyLabel, MakeDownlinkTooltip());
      toolTip1.SetToolTip(UplinkFrequencyLabel, MakeUplinkTooltip());
      UpdateTxButton();
    }

    private void RadioLinkToUi()
    {
      Changing = true;

      DownlinkModeCombobox.SelectedItem = RadioLink.DownlinkMode;
      UplinkModeCombobox.SelectedItem = RadioLink.UplinkMode;

      RitCheckbox.Checked = RadioLink.RitEnabled;
      RitSpinner.Value = (decimal)(RadioLink.RitOffset / 1000d);

      // downlink
      if (RadioLink.IsTerrestrial)
      {
        DownlinkManualSpinner.Value = 0;

        DownlinkLabel.Text = UiLocalizationService.Get("FrequencyWidget.Terrestrial");
        DownlinkLabel.ForeColor = Color.Red;
        DownlinkLabel.Font = DownlinkBoldFont;

        DownlinkDopplerCheckbox.Visible = false;
        DownlinkDopplerLabel.BackColor = SystemColors.Control;

        DownlinkManualCheckbox.Visible = false;
        DownlinkManualSpinner.BackColor = SystemColors.Control;

        DownlinkManualSpinner.Enabled = false;
        DownlinkModeCombobox.Enabled = true;
        label3.Enabled = label4.Enabled = false;
      }
      else if (!RadioLink.HasDownlink)
      {
        DownlinkManualSpinner.Value = 0;

        DownlinkLabel.Text = UiLocalizationService.Get("FrequencyWidget.NoDownlink");
        DownlinkLabel.ForeColor = SystemColors.GrayText;
        DownlinkLabel.Font = DownlinkRegularFont;

        DownlinkDopplerCheckbox.Visible = false;
        DownlinkDopplerLabel.BackColor = SystemColors.Control;

        DownlinkManualCheckbox.Visible = false;
        DownlinkManualSpinner.BackColor = SystemColors.Control;

        DownlinkManualSpinner.Enabled = false;
        DownlinkModeCombobox.Enabled = false;
        label3.Enabled = label4.Enabled = false;
      }
      else
      {
        DownlinkDopplerCheckbox.Checked = RadioLink.DownlinkDopplerCorrectionEnabled;
        DownlinkManualCheckbox.Checked = RadioLink.DownlinkManualCorrectionEnabled;
        DownlinkManualSpinner.Value = (decimal)(RadioLink.DownlinkManualCorrection / 1000d);

        DownlinkLabel.Text = UiLocalizationService.Get("FrequencyWidget.Downlink");
        DownlinkModeCombobox.Enabled = true;
        DownlinkLabel.ForeColor = SystemColors.ControlText;
        DownlinkLabel.Font = DownlinkRegularFont;

        DownlinkDopplerCheckbox.Visible = true;
        DownlinkDopplerLabel.BackColor = SystemColors.Window;

        DownlinkManualCheckbox.Visible = true;
        DownlinkManualSpinner.BackColor = SystemColors.Window;


        DownlinkManualSpinner.Enabled = true;
        label3.Enabled = label4.Enabled = true;
      }

      // uplink
      if (!RadioLink.HasUplink)
      {
        UplinkManualSpinner.Value = 0;

        UplinkLabel.Text = UiLocalizationService.Get("FrequencyWidget.NoUplink");

        UplinkDopplerCheckbox.Visible = false;
        UplinkDopplerLabel.BackColor = SystemColors.Control;

        UplinkManualCheckbox.Visible = false;
        UplinkManualSpinner.BackColor = SystemColors.Control;

        UplinkManualSpinner.Enabled = UplinkModeCombobox.Enabled = false;
        label5.Enabled = label6.Enabled = false;
      }
      else
      {
        UplinkDopplerCheckbox.Checked = RadioLink.UplinkDopplerCorrectionEnabled;
        UplinkManualCheckbox.Checked = RadioLink.UplinkManualCorrectionEnabled;
        UplinkManualSpinner.Value = (decimal)(RadioLink.UplinkManualCorrection / 1000d);

        UplinkLabel.Text = UiLocalizationService.Get("FrequencyWidget.Uplink");

        UplinkDopplerCheckbox.Visible = true;
        UplinkDopplerLabel.BackColor = SystemColors.Window;

        UplinkManualCheckbox.Visible = true;
        UplinkManualSpinner.BackColor = SystemColors.Window;

        UplinkManualSpinner.Enabled = UplinkModeCombobox.Enabled = true;
        label5.Enabled = label6.Enabled = true;
      }

      Changing = false;
      // The switch is positioned below the TX manual row for compactness,
      // but controls receiver AFC only. TX frequency is never affected.
      RxAfcCheckbox.Enabled = RadioLink.HasDownlink;
      SynchronizeTxAfc();

      FrequenciesToUi();
      ctx.WaterfallPanel?.ScaleControl.Refresh();
      ctx.WaterfallPanel?.WaterfallControl.OpenglControl.Refresh();
    }

    private void FrequenciesToUi()
    {
      if (!RadioLink.HasDownlink)
        DownlinkFrequencyLabel.Text = "000,000,000";
      else if (ctx.Settings.Cat.RxCat.ShowCorrectedFrequency)
        DownlinkFrequencyLabel.Text = $"{RadioLink.CorrectedDownlinkFrequency:n0}*";
      else
        DownlinkFrequencyLabel.Text = $"{RadioLink.DownlinkFrequency:n0}";

      if (RadioLink.UplinkFrequency == 0)
        UplinkFrequencyLabel.Text = "000,000,000";
      else if (ctx.Settings.Cat.TxCat.ShowCorrectedFrequency)
        UplinkFrequencyLabel.Text = $"{RadioLink.CorrectedUplinkFrequency:n0}*";
      else
        UplinkFrequencyLabel.Text = $"{RadioLink.UplinkFrequency:n0}";

      string sign = RadioLink.DopplerFactor >= 0 ? "" : "+";
      double offset = -RadioLink.DownlinkFrequency * RadioLink.DopplerFactor;
      DownlinkDopplerLabel.Text = offset == 0 ? "0,000" : $"{sign}{offset:n0}";

      sign = RadioLink.DopplerFactor > 0 ? "+" : "";
      offset = RadioLink.UplinkFrequency * RadioLink.DopplerFactor;
      UplinkDopplerLabel.Text = offset == 0 ? "0,000" : $"{sign}{offset:n0}";

      // downlink
      bool bright = ctx.CatControl.Rx?.IsRunning ?? false;
      if (SatnogsDbTransmitter.IsUhfFrequency(RadioLink.DownlinkFrequency))
        DownlinkFrequencyLabel.ForeColor = bright ? Color.Cyan : Color.Teal;
      else if (SatnogsDbTransmitter.IsVhfFrequency(RadioLink.DownlinkFrequency))
        DownlinkFrequencyLabel.ForeColor = bright ? Color.Yellow : Color.Olive;
      else
        DownlinkFrequencyLabel.ForeColor = bright ? Color.White : Color.Gray;
      toolTip1.SetToolTip(DownlinkFrequencyLabel, MakeDownlinkTooltip());

      // uplink
      bright = ctx.CatControl.Tx?.IsRunning ?? false;
      if (!RadioLink.HasUplink)
        UplinkFrequencyLabel.ForeColor = Color.Gray;
      else if (RadioLink.Tx!.IsUhf((long)RadioLink.UplinkFrequency))
        UplinkFrequencyLabel.ForeColor = bright ? Color.Cyan : Color.Teal;
      else if (RadioLink.Tx!.IsVhf((long)RadioLink.UplinkFrequency))
        UplinkFrequencyLabel.ForeColor = bright ? Color.Yellow : Color.Olive;
      else
        UplinkFrequencyLabel.ForeColor = bright ? Color.White : Color.Gray;
      toolTip1.SetToolTip(UplinkFrequencyLabel, MakeUplinkTooltip());

      UpdateTxButton();
      ctx.FrequencyControlPanel?.RefreshFromRadioLink();    
    }

    private string MakeUplinkTooltip()
    {
      if (RadioLink.UplinkFrequency == 0)
        return UiLocalizationService.Get("FrequencyWidget.NoUplinkFrequency");

      string tooltip = UiLocalizationService.Format("FrequencyWidget.NominalFrequency", RadioLink.UplinkFrequency) + "\n";

      if (!RadioLink.IsTerrestrial)
        tooltip += UiLocalizationService.Format("FrequencyWidget.CorrectedFrequency", RadioLink.CorrectedUplinkFrequency) + "\n";

      if (RadioLink.IsTransponder)
        tooltip += UiLocalizationService.Format("FrequencyWidget.TransponderOffset", RadioLink.TransponderOffset) + "\n";

      var transverter = ctx.Settings.Transverter;
      if (transverter.TxCatOffsetEnabled)
      {
        var catBand = transverter.GetCatBand(RadioLink.CorrectedUplinkFrequency);
        if (catBand != null)
          tooltip += UiLocalizationService.Format("FrequencyWidget.CatTransverterIf", (RadioLink.CorrectedUplinkFrequency - catBand.LoOffset) / 1e6) + "\n";
      }

      return tooltip + "\n" + UiLocalizationService.Get("FrequencyWidget.RightClick");
    }

    private string MakeDownlinkTooltip()
    {
      if (!RadioLink.HasDownlink)
        return UiLocalizationService.Get("FrequencyWidget.NoDownlinkFrequency");

      string tooltip = UiLocalizationService.Format("FrequencyWidget.NominalFrequency", RadioLink.DownlinkFrequency) + "\n";

      if (!RadioLink.IsTerrestrial)
        tooltip += UiLocalizationService.Format("FrequencyWidget.CorrectedFrequency", RadioLink.CorrectedDownlinkFrequency) + "\n";

      if (RadioLink.IsTransponder)
        tooltip += UiLocalizationService.Format("FrequencyWidget.TransponderOffset", RadioLink.TransponderOffset) + "\n";

      if (RadioLink.XitOffset != 0)
        tooltip += UiLocalizationService.Format("FrequencyWidget.XitOffset", RadioLink.XitOffset) + "\n";

      var transverter = ctx.Settings.Transverter;
      if (transverter.SdrOffsetEnabled)
      {
        var sdrBand = transverter.GetSdrBand(RadioLink.CorrectedDownlinkFrequency);
        if (sdrBand != null)
          tooltip += UiLocalizationService.Format("FrequencyWidget.SdrTransverterIf", (RadioLink.CorrectedDownlinkFrequency - sdrBand.LoOffset) / 1e6) + "\n";
      }
      if (transverter.RxCatOffsetEnabled)
      {
        var catBand = transverter.GetCatBand(RadioLink.CorrectedDownlinkFrequency);
        if (catBand != null)
          tooltip += UiLocalizationService.Format("FrequencyWidget.CatTransverterIf", (RadioLink.CorrectedDownlinkFrequency - catBand.LoOffset) / 1e6) + "\n";
      }

      return tooltip + "\n" + UiLocalizationService.Get("FrequencyWidget.ClickForManualEntry")
        + "\n" + UiLocalizationService.Get("FrequencyWidget.RightClick");
    }

    public void UiToRadioLink()
    {
      RadioLink.DownlinkMode = (Slicer.Mode)DownlinkModeCombobox.SelectedItem!;
      RadioLink.UplinkMode = (Slicer.Mode)UplinkModeCombobox.SelectedItem!;

      RadioLink.RitEnabled = RitCheckbox.Checked;
      RadioLink.RitOffset = (double)RitSpinner.Value * 1000;

      RadioLink.DownlinkDopplerCorrectionEnabled = DownlinkDopplerCheckbox.Checked;
      RadioLink.DownlinkManualCorrectionEnabled = DownlinkManualCheckbox.Checked;
      RadioLink.DownlinkManualCorrection = (double)DownlinkManualSpinner.Value * 1000;

      RadioLink.UplinkDopplerCorrectionEnabled = UplinkDopplerCheckbox.Checked;
      RadioLink.UplinkManualCorrectionEnabled = UplinkManualCheckbox.Checked;
      RadioLink.UplinkManualCorrection = (double)UplinkManualSpinner.Value * 1000;

      RadioLink.ComputeFrequencies();
    }

    private void UiControl_Changed(object sender, EventArgs e)
    {
      if (Changing) return;
      UiToRadioLink();
      RadioLink.ComputeFrequencies();

      // Manual RX/TX corrections, modes and correction enable states are persistent
      // satellite/operator settings. Save them immediately instead of relying on the
      // application-close path, which may not run after an exception or forced exit.
      ctx.Settings.SaveToFile();

      RadioLinkToRadio();
      FrequenciesToUi();

      ctx.QsoEntryPanel?.SetMode();
    }

    //----------------------------------------------------------------------------------------------
    //                                      menu
    //----------------------------------------------------------------------------------------------
    private void contextMenuStrip1_Opening(object sender, CancelEventArgs e)
    {
      bool showCorrected = GetClickedControl(sender) == DownlinkFrequencyLabel ?
        ctx.Settings.Cat.RxCat.ShowCorrectedFrequency : ctx.Settings.Cat.TxCat.ShowCorrectedFrequency;

      ShowCorrectedFrequencyMNU.Checked = showCorrected;
      ShowNominalFrequencyMNU.Checked = !showCorrected;
    }

    private void ShowNominalFrequencyMNU_Click(object sender, EventArgs e)
    {
      if (GetClickedControl(sender) == DownlinkFrequencyLabel)
        ctx.Settings.Cat.RxCat.ShowCorrectedFrequency = false;
      else
        ctx.Settings.Cat.TxCat.ShowCorrectedFrequency = false;

      FrequenciesToUi();
    }

    private void ShowCorrectedFrequencyMNU_Click(object sender, EventArgs e)
    {
      if (GetClickedControl(sender) == DownlinkFrequencyLabel)
        ctx.Settings.Cat.RxCat.ShowCorrectedFrequency = true;
      else
        ctx.Settings.Cat.TxCat.ShowCorrectedFrequency = true;
      FrequenciesToUi();
    }

    private Label GetClickedControl(object sender)
    {
      if (sender is ToolStripDropDownItem menuItem)
        sender = ((ToolStripDropDownItem)sender).Owner!;
      return (Label)((ContextMenuStrip)sender).SourceControl!;
    }

    private void DownlinkFrequencyLabel_Click(object sender, EventArgs e)
    {
      FrequencyDialog.Location = Cursor.Position;
      FrequencyDialog.SetInitialFrequency(RadioLink.DownlinkFrequency, "Tune to Frequency");
      FrequencyDialog.ShowDialog();
      if (FrequencyDialog.EnteredFrequency > 0)
        SetTerrestrialFrequency(FrequencyDialog.EnteredFrequency);
    }

    internal void ResetDownlinkBaseFrequency()
    {
      if (RadioLink.IsTerrestrial ||
          !RadioLink.HasDownlink ||
          RadioLink.TxCust == null)
        return;
      RadioLink.ResetDownlinkBaseFrequency();
      ctx.Settings.SaveToFile();
      ctx.WaterfallPanel?.RefreshFrequencyLabels();
      RadioLinkToRadio();
      RadioLinkToUi();
    }

    internal void ResetUplinkBaseFrequency()
    {
      if (!RadioLink.HasUplink || RadioLink.TxCust == null) return;
      ResetEchoReferences();
      RadioLink.ResetUplinkBaseFrequency();
      if (RadioLink.TxCust is { } target)
        ctx.Settings.Satellites.SaveEchoCalibration(target, 0, DateTime.UtcNow);
      ctx.Settings.SaveToFile();
      RadioLinkToRadio();
      RadioLinkToUi();
    }

    private void TxBtn_Click(object sender, EventArgs e)
    {
      if (ctx.CatControl.Tx?.CanPtt() != true)
        return;

      var ptt = ctx.CatControl.Tx.Ptt == true;
      SetPtt(!ptt);
    }

    private void BuildPttMenu()
    {
      var bind = new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.BindPtt"));
      bind.Click += (_, _) => BindPhysicalPttKey();

      var clear = new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.ClearPtt"));
      clear.Click += (_, _) =>
      {
        ctx.PttHotkey?.UpdateSettings();
        ctx.Settings.Cat.PttHotkey = Keys.None;
        ctx.Settings.SaveToFile();
        ctx.PttHotkey?.UpdateSettings();
        UpdateTxButton();
      };

      var suppress = new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.SuppressPtt"))
      {
        CheckOnClick = true
      };
      suppress.Click += (_, _) =>
      {
        ctx.Settings.Cat.SuppressPttHotkey = suppress.Checked;
        ctx.Settings.SaveToFile();
      };

      // Restore the traditional right-click subtone controls on the PTT
      // button. The separate arrow menu remains internally for compatibility,
      // but the normal operator path is now one compact transmit control.
      var ctcssEnabled =
        new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.EnableCtcss"));
      ctcssEnabled.Click += CtcssEnabledMnu_Click;

      var ctcssTone =
        new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.CtcssTone"));
      foreach (double tone in CtcssTones.All)
        ctcssTone.DropDownItems.Add(
          MakeToneMenuItem(
            tone,
            CtcssToneMnu_Click));

      var armingTone =
        new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.ArmingTone"));
      foreach (double tone in CtcssTones.All)
      {
        var item =
          MakeToneMenuItem(
            tone,
            ArmingToneMnu_Click);
        if (tone == CtcssTones.ARMING_TONE)
          item.Font =
            new Font(
              item.Font,
              FontStyle.Bold);
        armingTone.DropDownItems.Add(item);
      }

      PttMenu.Opening += (_, _) =>
      {
        Keys key = ctx.Settings.Cat.PttHotkey;
        bind.Text = key == Keys.None
          ? UiLocalizationService.Get("FrequencyWidget.BindPtt")
          : UiLocalizationService.Format("FrequencyWidget.ChangePtt", key);
        clear.Text = UiLocalizationService.Get("FrequencyWidget.ClearPtt");
        suppress.Text = UiLocalizationService.Get("FrequencyWidget.SuppressPtt");
        ctcssEnabled.Text = UiLocalizationService.Get("FrequencyWidget.EnableCtcss");
        ctcssTone.Text = UiLocalizationService.Get("FrequencyWidget.CtcssTone");
        armingTone.Text = UiLocalizationService.Get("FrequencyWidget.ArmingTone");
        clear.Enabled = key != Keys.None;
        suppress.Checked = ctx.Settings.Cat.SuppressPttHotkey;

        var tx = ctx.CatControl.Tx;
        bool fmUplink =
          RadioLink.HasUplink &&
          RadioLink.TxCust != null &&
          FmModes.Contains(RadioLink.UplinkMode);

        bool canSetTone =
          fmUplink &&
          tx?.CanSetCtcssTone() == true;
        bool canEnable =
          fmUplink &&
          tx?.CanEnableCtcss() == true;

        ctcssEnabled.Enabled = canEnable;
        ctcssEnabled.Checked =
          fmUplink &&
          RadioLink.CtcssEnabled;

        ctcssTone.Enabled = fmUplink;
        foreach (ToolStripItem item in ctcssTone.DropDownItems)
        {
          if (item.Tag is not double tone)
            continue;

          item.Enabled = canSetTone;
          item.ToolTipText = canSetTone
            ? string.Empty
            : UiLocalizationService.Get("FrequencyWidget.NoCatToneCommand");
          ((ToolStripMenuItem)item).Checked =
            fmUplink &&
            tone == RadioLink.CtcssTone;
        }

        armingTone.Enabled =
          fmUplink &&
          tx?.CanSendArmingTone() == true;
      };

      PttMenu.Items.Add(bind);
      PttMenu.Items.Add(clear);
      PttMenu.Items.Add(suppress);
      PttMenu.Items.Add(new ToolStripSeparator());
      PttMenu.Items.Add(ctcssEnabled);
      PttMenu.Items.Add(ctcssTone);
      PttMenu.Items.Add(armingTone);
      TxBtn.ContextMenuStrip = PttMenu;
    }

    private void BindPhysicalPttKey()
    {
      Keys? key = PttKeyCaptureForm.CaptureKey(
        this,
        ctx.Settings.Cat.PttHotkey);
      if (!key.HasValue)
        return;

      // Release only a PTT state actually initiated by the old physical key.
      ctx.PttHotkey?.UpdateSettings();

      ctx.Settings.Cat.PttHotkey = key.Value;
      ctx.Settings.SaveToFile();
      ctx.PttHotkey?.UpdateSettings();
      UpdateTxButton();
    }

    private void UpdateTxButton()
    {
      TxBtn.Visible = ctx.CatControl.Tx?.CanPtt() == true;
      var ptt = ctx.CatControl.Tx?.Ptt == true;
      Keys hotkey = ctx.Settings.Cat.PttHotkey;

      TxBtn.Text = UiLocalizationService.Get(
        ptt ? "FrequencyWidget.StopTx" : "FrequencyWidget.Transmit");
      toolTip1.SetToolTip(TxBtn, hotkey == Keys.None
        ? UiLocalizationService.Get("FrequencyWidget.TxHintNone")
        : UiLocalizationService.Format("FrequencyWidget.TxHintBound", hotkey));

      // CTCSS/subtone controls live in the transmit button's right-click menu.
      CtcssBtn.Visible = false;
    }




    //----------------------------------------------------------------------------------------------
    //                                      ctcss menu
    //----------------------------------------------------------------------------------------------
    // the tone entries of both commands are created here, the fixed items are in the designer.
    // the arming tone is a one-shot action and has no check mark, the default tone is shown in bold
    private void BuildCtcssMenu()
    {
      var boldFont = new Font(CtcssMenu.Font, FontStyle.Bold);

      foreach (double tone in CtcssTones.All)
      {
        SendToneMnu.DropDownItems.Add(MakeToneMenuItem(tone, CtcssToneMnu_Click));

        var armingItem = MakeToneMenuItem(tone, ArmingToneMnu_Click);
        if (tone == CtcssTones.ARMING_TONE) armingItem.Font = boldFont;
        SendArmingToneMnu.DropDownItems.Add(armingItem);
      }
    }

    private ToolStripMenuItem MakeToneMenuItem(double tone, EventHandler handler)
    {
      var item = new ToolStripMenuItem(CtcssTones.Format(tone)) { Tag = tone };
      item.Click += handler;
      return item;
    }

    private void CtcssBtn_MouseDown(object sender, MouseEventArgs e)
    {
      CtcssMenu.Show(CtcssBtn, new Point(CtcssBtn.Width, CtcssBtn.Height), ToolStripDropDownDirection.BelowLeft);
    }

    // reflect the state of the active transmitter, and what the connected radio can do.
    // unavailable commands are disabled with an explanation, never hidden
    private void CtcssMenu_Opening(object sender, CancelEventArgs e)
    {
      var tx = ctx.CatControl.Tx;
      bool canSetTone = tx?.CanSetCtcssTone() == true;
      bool hasTransmitter = RadioLink.TxCust != null;

      SendToneMnu.Enabled = hasTransmitter && tx?.CanEnableCtcss() == true;
      SendToneMnu.ToolTipText = tx?.CanEnableCtcss() == true ? string.Empty :
        "The radio does not support switching the CTCSS encoder over CAT";

      SendArmingToneMnu.Enabled = tx?.CanSendArmingTone() == true;
      SendArmingToneMnu.ToolTipText = SendArmingToneMnu.Enabled ? string.Empty :
        "The radio cannot select the tone or key the transmitter over CAT, send the arming tone from the front panel";

      CtcssEnabledMnu.Checked = hasTransmitter && RadioLink.CtcssEnabled;

      foreach (ToolStripItem item in SendToneMnu.DropDownItems)
      {
        if (item.Tag is not double tone) continue;
        item.Enabled = canSetTone;
        item.ToolTipText = canSetTone ? string.Empty :
          "The radio has no CAT command for the tone frequency, select the tone on the front panel";
        ((ToolStripMenuItem)item).Checked = hasTransmitter && tone == RadioLink.CtcssTone;
      }
    }

    // turns the encoder on and off without changing the tone selected for this transmitter
    private void CtcssEnabledMnu_Click(object sender, EventArgs e)
    {
      if (RadioLink.TxCust == null) return;

      RadioLink.CtcssEnabled = !RadioLink.CtcssEnabled;
      ctx.CatControl.Tx?.SetCtcssTone(RadioLink.CtcssTone, RadioLink.CtcssEnabled);
    }

    private void CtcssToneMnu_Click(object? sender, EventArgs e)
    {
      if (RadioLink.TxCust == null) return;

      RadioLink.CtcssTone = (double)((ToolStripMenuItem)sender!).Tag!;
      ctx.CatControl.Tx?.SetCtcssTone(RadioLink.CtcssTone, RadioLink.CtcssEnabled);
    }

    private void ArmingToneMnu_Click(object? sender, EventArgs e)
    {
      ctx.CatControl.Tx?.SendArmingTone((double)((ToolStripMenuItem)sender!).Tag!);
    }
  }
}
