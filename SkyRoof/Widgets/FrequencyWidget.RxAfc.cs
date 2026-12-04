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
  public partial class FrequencyWidget
  {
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
      if (ctx is not { } context) return double.NaN;
      double freq = context.CatControl.Rx?.LastReadRxFrequency ?? 0;
      if (freq <= 0) return double.NaN;
      if (context.Settings.Transverter.RxCatOffsetEnabled)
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

  }
}
