using System;

namespace SkyRoof.AFC
{
  public sealed partial class AfcController
  {
    private readonly AfcResidualKalman rfKalman = new(4,12);
    private bool rfActive;
    private int rfSign;
    private int rfHits;
    private long rfTrackId;
    private double rfEvidence;
    private DateTime rfFirstUtc;
    private double rfMaxCorrection;
    private double rfDeadband;

    private void ResetRfTracking(bool preserveBurst=false)
    {
      rfKalman.Reset();
      ResetSsbRelative();
      if(!preserveBurst)ResetBurst();
      rfActive = false;
      rfSign = rfHits = 0;
      rfTrackId=0;
      rfEvidence = 0;
      rfFirstUtc = default;
      rfMaxCorrection = rfDeadband = 0;
      state = state with { Stage = AfcTrackingStage.Acquire,
        ResidualRateHzPerSecond = 0, ResidualSigmaHz = double.NaN };
    }

    private double RfHorizon => state.Mode==AfcSignalMode.CW?10:5;

    private void ObserveRf(AfcObservation obs, AfcObservationContext context)
    {
      rfActive = true;
      rfMaxCorrection = context.MaxCorrectionHz;
      rfDeadband = obs.Mode == AfcSignalMode.FM ? context.FmDeadbandHz : context.ToneDeadbandHz;
      if (obs.Mode == AfcSignalMode.SSB && !obs.HasAbsoluteReference)
      { ObserveRfSpeech(obs,context); return; }
      int sign = context.ConfiguredSign is 1 or -1 ? context.ConfiguredSign :
        inferredSign is 1 or -1 ? inferredSign : context.NominalSign;
      bool aligned = !context.Transmitting && !context.CalibrationInProgress &&
        context.CatReadbackIsTimeAligned && double.IsFinite(context.CatReadbackHz) &&
        double.IsFinite(context.ModelRfHz) && context.ModelRfHz > 0;
      // Weak FM corroboration must compare the same RF residual even after
      // a CAT step. Unaligned or transmitting samples cannot establish it.
      bool weakFm = weakFmGate.Observe(obs with {
        SigmaHz = Math.Sqrt(obs.SigmaHz*obs.SigmaHz+
          context.CatUncertaintyHz*context.CatUncertaintyHz) },
        aligned && (sign is 1 or -1),
        sign*(context.CatReadbackHz-context.ModelRfHz),sign);
      bool valid = obs.HasAbsoluteReference && !obs.Ambiguous &&
        (obs.Confidence >= .6 || weakFm) && double.IsFinite(obs.IfOffsetHz) &&
        double.IsFinite(obs.SigmaHz) && obs.SigmaHz >= 0 &&
        obs.SigmaHz <= (obs.Mode == AfcSignalMode.FM ? 150 : 20);
      if (!valid || !aligned)
      {
        TickRf(obs.SampleUtc, context.Transmitting, true);
        // Explicit identity ambiguity is not an ordinary key-up gap. Keep
        // the accepted correction but stop extrapolating the disputed track.
        if(obs.Ambiguous && !context.Transmitting && state.State==AfcLockState.Locked)
          state=state with { State=AfcLockState.Coasting, Stage=AfcTrackingStage.Coast,
            CorrectionHz=acceptedCorrection, Detail="Unresolved target association; correction held" };
        return;
      }
      // A large actual/pending CAT step inside the PCM support produces
      // a mixture of RF coordinates, not one stationary tone. A narrowband
      // observation cannot be made precise by inflating R alone.
      if (obs.Mode == AfcSignalMode.CW &&
          context.CatUncertaintyHz > Math.Max(8,3*obs.SigmaHz))
      {
        TickRf(obs.SampleUtc,false,true);
        return;
      }
      UpdatePolarityEvidence(obs, context.ConfiguredSign, true, context.CatReadbackHz);
      sign = context.ConfiguredSign is 1 or -1 ? context.ConfiguredSign :
        inferredSign is 1 or -1 ? inferredSign : context.NominalSign;
      if (sign is not (1 or -1)) return;

      if (!anchored)
      {
        anchorIfHz = centerNext ? centerIfOffsetHz : obs.IfOffsetHz;
        anchored = true;
      }
      // Keep polarity inference on the actual IF error, not the RF state.
      bool recovering = TryHandleDivergence(obs, context, sign, obs.IfOffsetHz-anchorIfHz);
      if (recovering || (rfSign != 0 && sign != rfSign))
      {
        rfKalman.Reset();
        rfHits = 0;
        rfEvidence = 0;
        rfFirstUtc = default;
      }
      if (recovering || waitForManualSign || obs.SampleUtc < recoveryUntilUtc) return;
      rfSign = sign;
      if(obs.TargetTrackId>0 && rfTrackId>0 && obs.TargetTrackId!=rfTrackId)
      {
        rfKalman.Reset();rfHits=0;rfEvidence=0;rfFirstUtc=default;
      }
      if(obs.TargetTrackId>0) rfTrackId=obs.TargetTrackId;
      double z = AfcResidualKalman.ResidualHz(context.CatReadbackHz,
        obs.IfOffsetHz, anchorIfHz, sign, context.ModelRfHz);
      UpdateRfEstimate(obs,context,sign,z);
    }

    private void UpdateRfEstimate(AfcObservation obs,AfcObservationContext context,int sign,double z)
    {
      var previous = rfKalman.Estimate;
      bool reacquiring = previous is { } old &&
        (obs.SampleUtc-old.Utc).TotalSeconds > RfHorizon;
      if (reacquiring)
      {
        rfKalman.Reset();
        rfHits = 0;
        rfEvidence = 0;
        rfFirstUtc = default;
        previous = null;
      }
      double fraction = previous is { } prior
        ? Math.Clamp((obs.SampleUtc-prior.Utc).TotalSeconds /
          Math.Max(.05, obs.WindowSeconds > 0 ? obs.WindowSeconds : .8), .02, 1) : 1;
      // CAT quantization, readback and orbit timing dominate sub-Hz DSP
      // uncertainty. This floor is provisional until replay calibration.
      double sigma = Math.Sqrt(Math.Pow(Math.Max(obs.Mode == AfcSignalMode.FM ? 5 : 2, obs.SigmaHz),2) +
        context.CatUncertaintyHz * context.CatUncertaintyHz);
      if (!rfKalman.Update(obs.SampleUtc,z,sigma,fraction))
      {
        TickRf(obs.SampleUtc, false, true);
        return;
      }
      if (rfKalman.Estimate is not { } estimate) return;
      if (rfHits++ == 0) rfFirstUtc = obs.SampleUtc;
      double uncertainty = Math.Sqrt(estimate.FrequencyVariance);
      rfEvidence += fraction;
      bool coarse = (rfHits >= 2 && rfEvidence >= 1.25 && uncertainty <= (obs.Mode == AfcSignalMode.FM ? 150 : 20)) ||
        (obs.Confidence >= .9 && uncertainty <= (obs.Mode==AfcSignalMode.FM?30:5) &&
          (obs.Mode != AfcSignalMode.CW || rfHits >= 2 || uncertainty <= 2.5));
      bool fine = coarse && rfHits >= 3 && (obs.SampleUtc-rfFirstUtc).TotalSeconds >= .25 &&
        uncertainty <= (obs.Mode == AfcSignalMode.FM ? 30 : 5);
      var stage = fine ? AfcTrackingStage.FineTrack : coarse ? AfcTrackingStage.CoarseLock :
        reacquiring ? AfcTrackingStage.Reacquire : AfcTrackingStage.Acquire;
      double error = sign * (estimate.FrequencyHz - (context.CatReadbackHz-context.ModelRfHz));
      if (coarse && state.Control == AfcControlMode.Auto)
      {
        UpdateMeasuredRfCommand(obs,context,estimate);
      }
      state = state with { State = coarse ? AfcLockState.Locked : AfcLockState.Acquiring,
        Stage = stage, MappingSign = sign, ObservedIfOffsetHz = obs.IfOffsetHz,
        ErrorHz = error, CorrectionHz = acceptedCorrection, Confidence = obs.Confidence,
        LastObservationUtc = obs.SampleUtc, ResidualRateHzPerSecond = estimate.RateHzPerSecond,
        ResidualSigmaHz = uncertainty, Detail = stage.ToString() };
    }

    private void UpdateMeasuredRfCommand(AfcObservation obs,AfcObservationContext context,AfcResidualEstimate estimate)
    {
      double target=estimate.FrequencyHz;
      target=Math.Clamp(target,-context.MaxCorrectionHz,context.MaxCorrectionHz);
      double deadband=obs.Mode==AfcSignalMode.FM?context.FmDeadbandHz:context.ToneDeadbandHz;
      if(Math.Abs(target-acceptedCorrection)>=deadband)
      {
        acceptedCorrection=target;
      }
    }

    private void ObserveRfSpeech(AfcObservation obs,AfcObservationContext context)
    {
        if (context.AllowSsbRelative && state.Control == AfcControlMode.Auto)
        { ObserveSsbRelative(obs,context); return; }
        // Relative speech motion and modulo-pitch CFO are diagnostics, not
        // an absolute RF residual measurement. Preserve existing correction.
        TickRf(obs.SampleUtc, context.Transmitting, true);
        if (!context.Transmitting)
          state = state with { ObservedIfOffsetHz = obs.HasRelativeReference ? obs.IfOffsetHz : 0,
            Confidence = obs.Confidence, LastObservationUtc = obs.SampleUtc,
            Detail = obs.HasRelativeReference
              ? $"SSB relative shift {obs.IfOffsetHz:F1} Hz (assist)"
              : double.IsFinite(obs.StatisticalOffsetHz)
                ? $"SSB harmonic hypothesis {obs.StatisticalOffsetHz:F1} Hz (modulo pitch)"
                : "SSB awaiting reliable speech reference" };
    }

    // CAT worker remains the single hardware writer; extrapolate the fine
    // estimate only over its measured response time. Coasting/PTT keeps
    // the trusted correction and does not issue speculative updates.
    public double GetRxCorrectionAt(DateTime utc,double latencySeconds,bool transmitting)
    {
      lock(sync)
      {
        if(state.Control!=AfcControlMode.Auto)return 0;
        if(transmitting||state.Stage!=AfcTrackingStage.FineTrack||
            rfKalman.Estimate is not { } last||utc<last.Utc||
            (utc-last.Utc).TotalSeconds>.6||rfMaxCorrection<=0) return acceptedCorrection;
        // Keep the deadband-qualified absolute target as the baseline.
        // A rate estimate indistinguishable from zero is not evidence for
        // extra CAT writes. Lead only over the measured response time.
        if (Math.Abs(last.RateHzPerSecond) <= 2*Math.Sqrt(Math.Max(0,last.RateVariance)))
          return acceptedCorrection;
        var forecast=rfKalman.Predict(utc.AddSeconds(Math.Clamp(latencySeconds,0,1)));
        if (forecast is not { } p || Math.Sqrt(p.FrequencyVariance)>5)
          return acceptedCorrection;
        // Commit the absolute predicted correction, not an additive lead
        // on the old measurement. When prediction expires or a crossing
        // enters Coast, hold the last emitted command instead of jumping
        // backwards to the last measurement epoch.
        double target=Math.Clamp(p.FrequencyHz,-rfMaxCorrection,rfMaxCorrection);
        if(Math.Abs(target-acceptedCorrection)>=Math.Max(1,rfDeadband))
        {
          acceptedCorrection=target;
          state=state with { CorrectionHz=acceptedCorrection };
        }
        return acceptedCorrection;
      }
    }

    public AfcSoftwareIfTuning? SoftwareIfTuningAt(DateTime utc,double catHz,double modelRfHz,
      double modelRateHzPerSecond,bool transmitting)
    {
      lock(sync)
      {
        if(transmitting||state.Control!=AfcControlMode.Auto||!double.IsFinite(catHz)||
           !double.IsFinite(modelRfHz)||!double.IsFinite(modelRateHzPerSecond)||waitForManualSign)
          return null;
        if(state.State is not (AfcLockState.Locked or AfcLockState.Hold or AfcLockState.Lost)&&
           (rfHits<2||state.Stage==AfcTrackingStage.Acquire)&&ssbHits<2&&TryBurstTuning(utc,catHz,modelRfHz,modelRateHzPerSecond) is { } early)
          return early;
        if(state.State is not (AfcLockState.Locked or AfcLockState.Coasting)||
           state.MappingSign is not (1 or -1))return null;
        int sign=state.MappingSign;
        double target=acceptedCorrection,rate=0;
        if(state.Stage==AfcTrackingStage.FineTrack&&rfKalman.Estimate is { } last&&
           utc>=last.Utc&&(utc-last.Utc).TotalSeconds<=.6&&
           rfKalman.Predict(utc) is { } p&&Math.Sqrt(p.FrequencyVariance)<=5)
        {
          target=Math.Clamp(p.FrequencyHz,-rfMaxCorrection,rfMaxCorrection);
          rate=p.RateHzPerSecond;
        }
        return new(utc,state.Mode,AfcSoftwareIfTuning.RemainingHz(sign,target,catHz,modelRfHz),
          sign*(rate+modelRateHzPerSecond));
      }
    }

    public double ReceiverIfCoordinate(double actualCatRfHz,double modelRfHz,int nominalSign)
    {
      lock(sync)
      {
        int sign=rfSign is 1 or -1?rfSign:nominalSign;
        return sign is 1 or -1 && double.IsFinite(actualCatRfHz) && double.IsFinite(modelRfHz)
          ? sign*(modelRfHz-actualCatRfHz):double.NaN;
      }
    }

    public double PredictIfAt(DateTime utc, double actualCatRfHz, double modelRfHz)
    {
      lock (sync)
      {
        if (!rfActive || !anchored || rfSign == 0 ||
            (rfHits<2 && state.State!=AfcLockState.Locked) || !double.IsFinite(actualCatRfHz) ||
            !double.IsFinite(modelRfHz) || modelRfHz <= 0 || rfKalman.Estimate is not { } last ||
            (utc-last.Utc).TotalSeconds > RfHorizon || rfKalman.Predict(utc) is not { } forecast)
          return double.NaN;
        return anchorIfHz + rfSign * (forecast.FrequencyHz - (actualCatRfHz-modelRfHz));
      }
    }

    private void TickRf(DateTime utc, bool transmitting, bool missing = false)
    {
      if (rfKalman.Estimate is not { } last)
      {
        if (transmitting) state = state with { State = AfcLockState.Hold, Detail = "PTT active: AFC frozen" };
        else if (waitForManualSign)
        {
          double dtRelease = lastDecayTickUtc == default ? 0 : Math.Clamp((utc-lastDecayTickUtc).TotalSeconds,0,1);
          lastDecayTickUtc = utc;
          acceptedCorrection = Math.CopySign(Math.Max(0,Math.Abs(acceptedCorrection)-160*dtRelease),acceptedCorrection);
          state = state with { CorrectionHz=acceptedCorrection, State=AfcLockState.Coasting };
        }
        return;
      }
      double age = (utc-last.Utc).TotalSeconds;
      if (age < 0 || (age < .6 && !transmitting && !waitForManualSign)) return;
      bool lost = age > RfHorizon;
      var forecast = rfKalman.Predict(utc);
      double dt = lastDecayTickUtc == default ? 0 :
        Math.Clamp((utc-lastDecayTickUtc).TotalSeconds,0,1);
      lastDecayTickUtc = utc;
      if (!transmitting && waitForManualSign)
        acceptedCorrection = Math.CopySign(Math.Max(0,Math.Abs(acceptedCorrection)-160*dt),acceptedCorrection);
      else if (!transmitting && age > 30 && lossPolicy == AfcSignalLossPolicy.GentleRelease)
        acceptedCorrection = Math.CopySign(Math.Max(0,Math.Abs(acceptedCorrection)-10*dt),acceptedCorrection);
      state = state with { State = transmitting ? AfcLockState.Hold : lost ? AfcLockState.Lost : AfcLockState.Coasting,
        Stage = lost ? AfcTrackingStage.Reacquire : AfcTrackingStage.Coast,
        CorrectionHz = acceptedCorrection, ResidualSigmaHz = forecast is { } p ? Math.Sqrt(p.FrequencyVariance) : double.NaN,
        Detail = transmitting ? "PTT active: AFC frozen" : lost ? "Reacquiring selected target" : "RF residual prediction; correction held" };
    }
  }
}
