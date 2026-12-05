using System;

namespace SkyRoof.AFC
{
  public sealed partial class AfcController
  {
    private DateTime ssbReferenceUtc,ssbPendingUtc;
    private double ssbPendingCoordinate,ssbPendingUncertainty;
    private double ssbReferenceCoordinate,ssbResidual,ssbVariance;
    private int ssbHits,ssbSign;

    private void ResetSsbRelative()
    {
      ssbReferenceUtc=ssbPendingUtc=default;ssbReferenceCoordinate=ssbResidual=ssbVariance=0;
      ssbPendingCoordinate=ssbPendingUncertainty=0;
      ssbHits=ssbSign=0;
    }

    // A difference measurement is not an absolute carrier. Anchor at the
    // operator's existing tuning, and never integrate an unobserved gap.
    private void ObserveSsbRelative(AfcObservation obs,AfcObservationContext ctx)
    {
      int sign=ctx.ConfiguredSign is 1 or -1?ctx.ConfiguredSign:ctx.NominalSign;
      if(ctx.Transmitting||ctx.CalibrationInProgress||!ctx.CatReadbackIsTimeAligned||
          !double.IsFinite(ctx.CatReadbackHz)||!double.IsFinite(ctx.ModelRfHz)||
          ctx.ModelRfHz<=0||sign is not (1 or -1))
      {
        ResetSsbRelative();
        TickRf(obs.SampleUtc,ctx.Transmitting,true);
        return;
      }
      double coordinate=ctx.CatReadbackHz-ctx.ModelRfHz;
      bool linked=ssbSign==sign&&IsSpeechLink(obs,ssbReferenceUtc);
      if(!linked&&ssbSign==sign&&IsSpeechLink(obs,ssbPendingUtc))
      {
        SetSpeechAnchor(ssbPendingUtc,ssbPendingCoordinate,ssbPendingUncertainty,sign);
        linked=true;
      }
      if(!linked)
      {
        // A missing fit does not erase a recent real anchor immediately.
        // Only an explicit future differential observation can bridge it.
        if(ssbReferenceUtc!=default&&ssbSign==sign&&
            (obs.SampleUtc-ssbReferenceUtc).TotalSeconds is >0 and <=.375)
        {
          ssbPendingUtc=obs.SampleUtc;ssbPendingCoordinate=coordinate;
          ssbPendingUncertainty=ctx.CatUncertaintyHz;
        }
        else SetSpeechAnchor(obs.SampleUtc,coordinate,ctx.CatUncertaintyHz,sign);
        state=state with { State=AfcLockState.Coasting,Stage=AfcTrackingStage.Coast,
          Detail="SSB relative reference rebased; correction held",Confidence=obs.Confidence };
        return;
      }
      ssbPendingUtc=default;
      double elapsed=(obs.SampleUtc-ssbReferenceUtc).TotalSeconds;
      ssbResidual+=coordinate-ssbReferenceCoordinate+sign*obs.IfOffsetHz;
      ssbVariance+=obs.SigmaHz*obs.SigmaHz+ctx.CatUncertaintyHz*ctx.CatUncertaintyHz;
      ssbReferenceUtc=obs.SampleUtc;ssbReferenceCoordinate=coordinate;
      // Correlated differences accumulate uncertainty; do not claim
      // sub-Hz precision from repeated overlapping speech windows.
      double sigma=Math.Max(3,Math.Sqrt(ssbVariance));
      if(!rfKalman.Update(obs.SampleUtc,ssbResidual,sigma,
          Math.Clamp(elapsed/Math.Max(.05,obs.WindowSeconds),.02,1)))
      {
        ResetSsbRelative();TickRf(obs.SampleUtc,false,true);return;
      }
      if(rfKalman.Estimate is not { } estimate)return;
      ssbHits++;
      double error=estimate.FrequencyHz-coordinate;
      if(ssbHits>=2&&Math.Abs(estimate.FrequencyHz-acceptedCorrection)>=ctx.ToneDeadbandHz)
        acceptedCorrection=Math.Clamp(estimate.FrequencyHz,-ctx.MaxCorrectionHz,ctx.MaxCorrectionHz);
      state=state with { State=ssbHits>=2?AfcLockState.Locked:AfcLockState.Acquiring,
        Stage=ssbHits>=3?AfcTrackingStage.FineTrack:ssbHits>=2?AfcTrackingStage.CoarseLock:AfcTrackingStage.Acquire,
        ObservedIfOffsetHz=obs.IfOffsetHz,ErrorHz=sign*error,CorrectionHz=acceptedCorrection,
        MappingSign=sign,Confidence=obs.Confidence,LastObservationUtc=obs.SampleUtc,
        ResidualRateHzPerSecond=estimate.RateHzPerSecond,
        ResidualSigmaHz=Math.Sqrt(estimate.FrequencyVariance),
        Detail="SSB differential tracking (operator reference)" };
    }

    private static bool IsSpeechLink(AfcObservation obs,DateTime epoch)
      => epoch!=default&&obs.RelativeReferenceUtc==epoch&&obs.SampleUtc>epoch&&
        (obs.SampleUtc-epoch).TotalSeconds<=1&&obs.HasRelativeReference&&!obs.Ambiguous&&
        obs.Confidence>=.6&&double.IsFinite(obs.IfOffsetHz)&&double.IsFinite(obs.SigmaHz)&&
        obs.SigmaHz>0&&obs.SigmaHz<=30;

    private void SetSpeechAnchor(DateTime epoch,double coordinate,double uncertainty,int sign)
    {
      ssbReferenceUtc=epoch;ssbReferenceCoordinate=ssbResidual=coordinate;
      ssbVariance=4+uncertainty*uncertainty;ssbHits=0;ssbSign=sign;ssbPendingUtc=default;
      rfKalman.Reset();
      rfKalman.Update(epoch,ssbResidual,Math.Sqrt(ssbVariance));
    }
  }
}
