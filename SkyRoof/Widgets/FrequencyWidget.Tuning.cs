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

    // Share the existing RX-only RadioLink transaction. The receiver
    // coordinate is either actual SDR mixing or time-aligned CAT readback.
    internal bool TryTuneCwSdr(double afHz,DateTime sampleUtc,
      (DateTime Utc,double ModelRf) anchor,out string feedback)
    {
      feedback="CW Tune RX requires an active native SDR CW slicer.";
      if(ctx.Settings.CwConsole.AudioSource!=CwReceiveAudioSource.SDR||
         ctx.Slicer?.Enabled!=true||ctx.Slicer.CurrentMode!=Slicer.Mode.CW||
         CurrentIfAfRadioMode!=Slicer.Mode.CW)return false;
      if(afHz is <350 or >850||!ctx.Slicer.CwRfCoordinates.TryGet(sampleUtc,out double receiverRf))
      {feedback="No applied SDR RF coordinate for this CW observation.";return false;}
      return TryTuneCwReference(afHz,600,1,receiverRf,sampleUtc,anchor,out feedback);
    }

    internal bool TryTuneCwExternal(double afHz,DateTime sampleUtc,
      (DateTime Utc,double ModelRf) anchor,IcomScopeHardwareFilter? filter,out string feedback)
    {
      var settings=ctx.Settings.CwConsole;
      feedback="Set the actual CW Normal Side and measured external AF delay in CW settings.";
      if(settings.AudioSource==CwReceiveAudioSource.SDR||settings.ExternalCwNormalSide is not (1 or -1)||
         !double.IsFinite(settings.ExternalAfDelayMs)||settings.ExternalAfDelayMs<0||
         settings.ExternalAfDelayMs>10000)return false;
      DateTime rfUtc=sampleUtc.AddMilliseconds(-settings.ExternalAfDelayMs);
      if(filter is null||filter.PitchHz is not int pitch||!filter.IsFresh(rfUtc)||
         !AfcCatTimeline.TryWindowReadback(filter.CapturedUtc,.5,out long surveyCat,out double surveyUncertainty)||
         Math.Abs(surveyCat-filter.DialHz)>Math.Max(3,surveyUncertainty))
      {feedback="Waiting for matching RX mode/pitch and CAT history.";return false;}
      int side=CW.CwTuneGeometry.CwSide(filter.Mode,settings.ExternalCwNormalSide);
      if(side==0||!AfcCatTimeline.TryWindowReadback(rfUtc,.1,out _,out double uncertainty)||uncertainty>Math.Max(5,Math.Abs(afHz-pitch)*.25))
      {feedback="CW receiver coordinate is uncertain during a CAT transition.";return false;}
      double receiverRf=GetAfcReadbackAt(rfUtc);
      return TryTuneCwReference(afHz,pitch,side,receiverRf,rfUtc,anchor,out feedback);
    }

    private bool TryTuneCwReference(double afHz,double pitch,int side,double receiverRf,DateTime sampleUtc,
      (DateTime Utc,double ModelRf) anchor,out string feedback)
    {
      feedback="RX tuning is unavailable during TX, echo measurement or AFC calibration.";
      if(IsAfcTransmitting||CwEchoMeasuring||afcCalibrationActive)return false;
      double replayed=anchor.Utc==default?double.NaN:GetAfcModelRfAt(anchor.Utc);
      if(!double.IsFinite(anchor.ModelRf)||!double.IsFinite(replayed)||Math.Abs(replayed-anchor.ModelRf)>.5||
         !CW.CwTuneGeometry.TryRfDelta(afHz,pitch,side,receiverRf,GetAfcModelRfAt(sampleUtc),out double delta))
      {feedback="CW AF/RF tuning reference changed or is not established; select a new observation.";return false;}
      if(Math.Abs(delta)<.5&&Math.Abs(AfcRxOffset)<.5){feedback=$"Already centered at {pitch:0} Hz.";return true;}
      if(!TuneDownlinkToFrequency(RadioLink.CorrectedDownlinkFrequency+delta,true,false,resetRxAfc:true))
      {feedback="The existing radio link did not accept this RIT target.";return false;}
      feedback=$"RX RIT requested: {delta:+0.0;-0.0;0.0} Hz (pitch {pitch:0} Hz); check the next AF observation.";
      return true;
    }

    internal bool TryTuneSelectedSdrDownlink(double rfHz)
    {
      var outcome = RadioLink.TuneSelectedSdrDownlink(ctx.Sdr?.Enabled == true,
        ctx.SatelliteSelector.SelectedTransmitter, rfHz, ctx.CatControl.Q65CatActive ||
        IsAfcTransmitting || ctx.Runtime.OtherAudioTxActive || afcCalibrationActive);
      if (outcome == RadioLink.WidebandClick.Tuned)
      {
        AfcController.OnUserTune();
        SuppressCatTuneFeedback();
        // Reuse the LIVE engines only. The SDR slicer always follows RX;
        // a duplex rig also has RX CAT, a TX-only rig has no RX engine.
        // Do not call SetTransmitter/ApplyTune (these can acquire devices).
        RadioLinkToRadio();
        RadioLinkToUi();
      }
      return outcome != RadioLink.WidebandClick.OutsideSelection;
    }

    internal bool TuneDownlinkToFrequency(
      double targetFrequency,
      bool useRit,
      bool lightweightUi, bool resetRxAfc=false)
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

      if(resetRxAfc)AfcController.OnUserTune();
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
      if (ctx.CatControl.Q65CatActive) return;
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
            ctx.CatControl.Rx?.LastReadRxFrequency ?? 0, DateTime.UtcNow)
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
      if (ctx.CatControl.Q65CatActive) return;
      if (IsCatTuneFeedbackSuppressed())
      {
        RadioLinkToRadio();
        return;
      }

      // when FT4 XIT is on, ignore dial knob
      if (RadioLink.XitOffset != 0) return;

      if (ctx.CatControl.Tx is not { } tx) return;
      int delta = (int)(tx.LastReadTxFrequency - RadioLink.CorrectedUplinkFrequency);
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
    //                                     internal set
  }
}
