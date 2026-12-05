using System;
using System.Drawing;
using System.Windows.Forms;

namespace SkyRoof.AFC
{
  public sealed partial class AfcControlForm
  {
    private bool AutoAllowed => owner.RadioLink.HasDownlink &&
      ctx.CatControl.Rx != null &&
      (currentMode != AfcSignalMode.SSB || ctx.Settings.Afc.SsbPilotEnabled || ctx.Settings.Afc.SsbRelativeEnabled);

    internal bool SetAutomaticTracking(bool enabled)
    {
      if (enabled)
      {
        currentMode = owner.CurrentAfcMode;
        if (!AutoAllowed)
        {
          MessageBox.Show(this,
            "RX AFC Auto requires an RX CAT connection, a downlink, and for SSB a stable pilot or explicitly enabled relative tracking.",
            "RX AFC", MessageBoxButtons.OK, MessageBoxIcon.Information);
          return false;
        }
        ctx.Settings.Afc.Control = AfcControlMode.Auto;
        if (!active && !Start()) return false;
        owner.AfcController.Configure(currentMode, AfcControlMode.Auto);
        owner.UpdateRxAfcCheckbox(true);
        ctx.Settings.SaveToFile();
        RefreshDisplay();
        return true;
      }

      if (active)
      {
        SwitchControl(AfcControlMode.Assist);
        if (!Visible)
        {
          Stop();
          Close();
        }
      }
      else owner.UpdateRxAfcCheckbox(false);
      return true;
    }

    internal void AbortPolarityCalibration()
    {
      polarityProbe.Reset();
      owner.SetAfcCalibrationOffsetHz(0, false);
    }

    private void OnTargetInvalidated()
    {
      CancelCwEcho();
      AbortPolarityCalibration();
      if (!active) return;
      input.InvalidateTarget();
      spectrum.ClearHistory();
      currentMode = owner.CurrentAfcMode;
      if (!AutoAllowed && ctx.Settings.Afc.Control == AfcControlMode.Auto)
      {
        ctx.Settings.Afc.Control = AfcControlMode.Assist;
        owner.UpdateRxAfcCheckbox(false);
        ctx.Settings.SaveToFile();
        // No reason to retain an invisible capture when the newly selected
        // satellite has no receiver or lacks a valid SSB reference.
        if (!Visible) { Stop(); Close(); return; }
      }
      owner.AfcController.Configure(currentMode, EffectiveControl());
      if (currentMode == AfcSignalMode.SSB && ctx.Settings.Afc.SsbPilotEnabled)
        owner.AfcController.CenterOn(ctx.Settings.Afc.DesiredOffsetHz);
    }

    private void OnSpectrumTargetSelected(double offset)
    {
      if (SelectCwEchoTarget(offset) || tabs.SelectedTab == echoPage) return;
      if (!active || !AfcSpectrumReference.Select(
          ctx.Settings.Afc, currentMode, offset)) return;
      ReacquireSpectrumReference("Operator selected IF candidate");
    }

    private void OnSpectrumReferenceResetRequested()
    {
      if (SelectCwEchoTarget(ctx.Settings.Afc.TargetOffsetHz) || tabs.SelectedTab == echoPage) return;
      AfcSpectrumReference.Reset(ctx.Settings.Afc, currentMode);
      ReacquireSpectrumReference("Operator reset IF reference");
    }

    private void ReacquireSpectrumReference(string reason)
    {
      var cfg = ctx.Settings.Afc;
      if (active)
      {
        input.UpdateTarget(currentMode, cfg.SsbPilotEnabled,
          AfcSpectrumReference.AnalysisOffset(cfg, currentMode));
        // Mouse clicks cannot bypass the normal CAT/IF confidence gate.
        owner.AfcController.Reset(reason);
        owner.AfcController.Configure(currentMode, EffectiveControl());
      }
      spectrum.SetMeasurement(null,
        AfcSpectrumReference.DisplayMarker(cfg, currentMode));
      settingsGrid.Refresh();
      ctx.Settings.SaveToFile();
      RefreshDisplay();
    }

    private void Settings_PropertyValueChanged(
      object? sender, PropertyValueChangedEventArgs e)
    {
      string name = e.ChangedItem.PropertyDescriptor?.Name ?? "";
      if (name == nameof(AfcSettings.SignalLossPolicy))
        owner.AfcController.ConfigureSignalLoss(ctx.Settings.Afc.SignalLossPolicy);
      if (name == nameof(AfcSettings.AcquisitionPreset))
      {
        input.SetAcquisitionPreset(ctx.Settings.Afc.AcquisitionPreset);
        if (active)
        {
          owner.AfcController.Reset("Acquisition strategy changed");
          owner.AfcController.Configure(currentMode, EffectiveControl());
          if (currentMode == AfcSignalMode.SSB &&
              ctx.Settings.Afc.SsbPilotEnabled)
            owner.AfcController.CenterOn(ctx.Settings.Afc.DesiredOffsetHz);
        }
      }
      if (name == nameof(AfcSettings.RfIfSign))
      {
        AbortPolarityCalibration();
        // A verified user direction change clears an earlier mismatch
        // and starts a fresh target without a stale residual servo offset.
        owner.AfcController.Reset("RF/IF sign changed by operator");
        if (active)
          owner.AfcController.Configure(currentMode, EffectiveControl());
      }
      if (active)
      {
        if (name is nameof(AfcSettings.InputDeviceId) or
            nameof(AfcSettings.CaptureChannel) or
            nameof(AfcSettings.LoopbackDeviceId) or
            nameof(AfcSettings.InputSource) or
            nameof(AfcSettings.IfReferenceHz))
          Restart();
        else if (name is nameof(AfcSettings.TargetOffsetHz) or
                 nameof(AfcSettings.SsbPilotEnabled) or nameof(AfcSettings.SsbRelativeEnabled))
        {
          input.UpdateTarget(currentMode, ctx.Settings.Afc.SsbPilotEnabled,
            AfcSpectrumReference.AnalysisOffset(ctx.Settings.Afc, currentMode));
          owner.AfcController.Reset("Target parameters changed");
          owner.AfcController.Configure(currentMode, EffectiveControl());
        }
        else if (name == nameof(AfcSettings.Control))
          owner.AfcController.Configure(currentMode, EffectiveControl());
      }
      if (name == nameof(AfcSettings.SpectrumRefLevelDb))
        spectrum.SetReferenceLevel(ctx.Settings.Afc.SpectrumRefLevelDb);
      if (!AutoAllowed && ctx.Settings.Afc.Control == AfcControlMode.Auto)
        ctx.Settings.Afc.Control = AfcControlMode.Assist;
      owner.UpdateRxAfcCheckbox(active && EffectiveControl() == AfcControlMode.Auto);
      ctx.Settings.SaveToFile();
      RefreshDisplay();
    }

    private void SwitchControl(AfcControlMode control)
    {
      if (!active) return;
      if (control == AfcControlMode.Auto && !AutoAllowed) return;
      // No deliberate CAT tuning/restore cycle is needed to start Auto.
      AbortPolarityCalibration();
      ctx.Settings.Afc.Control = control;
      owner.AfcController.Configure(currentMode, EffectiveControl());
      if (currentMode == AfcSignalMode.SSB && ctx.Settings.Afc.SsbPilotEnabled &&
          control == AfcControlMode.Auto)
        owner.AfcController.CenterOn(ctx.Settings.Afc.DesiredOffsetHz);
      owner.UpdateRxAfcCheckbox(control == AfcControlMode.Auto);
      ctx.Settings.SaveToFile();
      RefreshDisplay();
    }

    private void OnObservation(AfcObservation observation)
    {
      if (!active || !IsHandleCreated || IsDisposed) return;
      try
      {
        BeginInvoke((Action)(() =>
        {
          if (!active || IsDisposed || owner.IsDisposed ||
              observation.Mode != currentMode ||
              observation.Generation != input.Generation) return;
          if (ObserveCwEcho(observation)) return;
          if(observation.BurstKind!=AfcBurstKind.None&&observation.WindowEndUtc!=default&&
             DateTime.UtcNow-observation.WindowEndUtc>TimeSpan.FromMilliseconds(250))return;
          var cfg = ctx.Settings.Afc;
          double readback = owner.GetAfcWindowReadback(observation, out double catUncertainty);
          // Resolve the nominal IC-9700 12-kHz IF axis from the current
          // receive mode without injecting a CAT probe or restore sequence.
          // The controller still checks fresh IF, PTT, and closed-loop
          // divergence; the user can override an inverted hardware path.
          int nominal = AfcDirectionResolver.Resolve(0,
            owner.RadioLink.TxCust != null
              ? owner.RadioLink.DownlinkMode : Slicer.Mode.USB);
          bool ownReadback = owner.IsAfcReadbackConfirmedAt(observation.SampleUtc);
          owner.AfcController.Observe(observation,
            new AfcObservationContext(
              readback, cfg.RfIfSign,
              Math.Clamp(cfg.MaxCorrectionHz, 1, 10000),
              Math.Clamp(cfg.FmDeadbandHz, 1, 500),
              Math.Clamp(cfg.ToneDeadbandHz, .5, 100),
              owner.IsAfcTransmitting,
              CatReadbackIsTimeAligned: double.IsFinite(readback),
              ConfirmedOwnAfcReadback: ownReadback,
              CalibrationInProgress: false,
              NominalSign: nominal, UseRfResidual: true,
              ModelRfHz: owner.GetAfcModelRfAt(observation.SampleUtc), CatUncertaintyHz: catUncertainty,
              AllowSsbRelative: cfg.SsbRelativeEnabled && !cfg.SsbPilotEnabled));
          if(observation.BurstKind!=AfcBurstKind.None)
          {
            // A provisional callback updates only AF; do not invoke the
            // CAT writer, watchdog or confirmed-target hint calculation.
            RefreshSoftwareIfTuning();
            return;
          }
          var tracking = owner.AfcController.Snapshot;
          if (tracking.State != lastLoggedLockState ||
              (observation.SampleUtc - lastLoggedAfcUtc).TotalSeconds >= 1)
          {
            Serilog.Log.Information(
              "AFC trace: mode={Mode} state={State} confidence={Confidence:F2} " +
              "sigmaHz={Sigma:F1} reference={Reference} ambiguous={Ambiguous} " +
              "measuredIfHz={MeasuredIfHz:F1} predictedIfHz={PredictedIfHz:F1} " +
              "errorHz={ErrorHz:F1} rxCorrectionHz={CorrectionHz:F1} " +
              "mappingSign={Sign} catReadbackHz={CatHz:F0} " +
              "ownAfcReadback={OwnReadback} ptt={Ptt} generation={Generation} detail={Detail}",
              currentMode, tracking.State, observation.Confidence,
              observation.SigmaHz, observation.HasAbsoluteReference,
              observation.Ambiguous, observation.IfOffsetHz,
              tracking.ObservedIfOffsetHz, tracking.ErrorHz,
              tracking.CorrectionHz, tracking.MappingSign, readback,
              ownReadback, owner.IsAfcTransmitting,
              observation.Generation, tracking.Detail);
            lastLoggedLockState = tracking.State;
            lastLoggedAfcUtc = observation.SampleUtc;
          }
          spectrum.SetMeasurement(
            observation.HasAbsoluteReference && observation.Confidence > 0
              ? observation.IfOffsetHz : null,
            AfcSpectrumReference.DisplayMarker(cfg, currentMode));
          owner.ApplyAfcRxCorrection();
          RefreshDisplay();
        }));
      }
      catch (InvalidOperationException ex) when (
        IsDisposed || Disposing || !IsHandleCreated)
      {
        // Benign race: a queued IF callback arrived as the WinForms handle closed.
        Serilog.Log.Debug("Ignoring AFC UI callback after form teardown");
      }
      catch (InvalidOperationException ex)
      {
        Serilog.Log.Warning(ex, "AFC UI callback could not be marshalled");
      }
    }

    private bool Start()
    {
      try
      {
        currentMode = owner.CurrentAfcMode;
        AbortPolarityCalibration();
        var cfg = ctx.Settings.Afc;
        input.SetAcquisitionPreset(cfg.AcquisitionPreset);
        if (cfg.InputSource == AfcIfSource.WasapiCapture &&
            ctx.IfAf?.IsRunning == true &&
            string.Equals(ctx.IfAf.InputDeviceId, cfg.InputDeviceId,
              StringComparison.Ordinal) &&
            ctx.IfAf.CaptureChannel == cfg.CaptureChannel)
          input.StartShared(ctx.IfAf, cfg.IfReferenceHz, currentMode,
            cfg.SsbPilotEnabled, AfcSpectrumReference.AnalysisOffset(cfg, currentMode));
        else
          input.Start(cfg.InputDeviceId, cfg.IfReferenceHz, currentMode,
            cfg.SsbPilotEnabled, AfcSpectrumReference.AnalysisOffset(cfg, currentMode),
            cfg.InputSource, cfg.LoopbackDeviceId, cfg.CaptureChannel);
        if (!input.IsRunning)
          throw new InvalidOperationException("12 kHz IF input did not start. Check routing.");
        active = true;
        input.DisplayEnabled = Visible;
        spectrum.ClearHistory();
        displayUtc = default;
        inputRms = double.NaN;
        cfg.Enabled = true;
        if (!AutoAllowed && cfg.Control == AfcControlMode.Auto)
          cfg.Control = AfcControlMode.Assist;
        owner.AfcController.Configure(currentMode, EffectiveControl());
        owner.AfcController.ConfigureSignalLoss(cfg.SignalLossPolicy);
        owner.UpdateRxAfcCheckbox(EffectiveControl() == AfcControlMode.Auto);
        if (currentMode == AfcSignalMode.SSB && cfg.SsbPilotEnabled)
          owner.AfcController.CenterOn(cfg.DesiredOffsetHz);
        ctx.Settings.SaveToFile();
        RefreshDisplay();
        return true;
      }
      catch (Exception ex)
      {
        active = false;
        input.Stop();
        ctx.Settings.Afc.Enabled = false;
        ctx.Settings.Afc.Control = AfcControlMode.Assist;
        owner.AfcController.Reset("IF input failed");
        AbortPolarityCalibration();
        owner.UpdateRxAfcCheckbox(false);
        MessageBox.Show(this, ex.Message, "AFC IF capture",
          MessageBoxButtons.OK, MessageBoxIcon.Warning);
        RefreshDisplay();
        return false;
      }
    }

    private void Stop()
    {
      ctx.IfAf?.SetAfcSoftwareTuning(null);
      CancelCwEcho();
      active = false;
      input.DisplayEnabled = false;
      input.Stop();
      spectrum.ClearHistory();
      owner.AfcController.Reset("Stopped by operator");
      AbortPolarityCalibration();
      ctx.Settings.Afc.Enabled = false;
      ctx.Settings.Afc.Control = AfcControlMode.Assist;
      owner.UpdateRxAfcCheckbox(false);
      ctx.Settings.SaveToFile();
      RefreshDisplay();
    }

    private void Restart()
    {
      if (!active) return;
      bool wasAuto = EffectiveControl() == AfcControlMode.Auto;
      Stop();
      if (wasAuto) ctx.Settings.Afc.Control = AfcControlMode.Auto;
      if (Start() && wasAuto) owner.UpdateRxAfcCheckbox(true);
    }

    // Stable controller diagnostic identifiers remain English.
  }
}
