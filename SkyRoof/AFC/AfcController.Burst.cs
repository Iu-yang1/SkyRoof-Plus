using System;

namespace SkyRoof.AFC
{
  public sealed partial class AfcController
  {
    private DateTime burstUntil,burstReferenceUtc,burstObservedUtc;
    private double burstResidual,burstReferenceCoordinate;
    private int burstSign;
    private bool burstValid;
    private double? burstAnchor;
    private void ResetBurst()
    {
      burstUntil=burstReferenceUtc=burstObservedUtc=default;burstResidual=burstReferenceCoordinate=0;
      burstSign=0;burstValid=false;burstAnchor=null;
    }

    private void ObserveBurst(AfcObservation obs,AfcObservationContext context)
    {
      int sign=context.ConfiguredSign is 1 or -1?context.ConfiguredSign:
        inferredSign is 1 or -1?inferredSign:context.NominalSign;
      if(context.Transmitting||context.CalibrationInProgress||!context.CatReadbackIsTimeAligned||
         !double.IsFinite(context.CatReadbackHz)||!double.IsFinite(context.ModelRfHz)||
         context.ModelRfHz<=0||sign is not (1 or -1)||waitForManualSign||
         obs.Ambiguous||!double.IsFinite(context.CatUncertaintyHz))
      { ResetBurst();return; }
      if(obs.BurstKind==AfcBurstKind.NoSignal)
      {
        if(obs.Mode!=AfcSignalMode.CW)ResetBurst();
        return;
      }
      double coordinate=context.CatReadbackHz-context.ModelRfHz;
      if(burstSign!=sign)ResetBurst();
      burstSign=sign;
      if(obs.BurstKind is AfcBurstKind.StatisticalCandidate or AfcBurstKind.RelativeCandidate)
      {
        ObserveBurstSpeech(obs,context,coordinate);
        return;
      }
      if(obs.BurstKind!=AfcBurstKind.AbsoluteCandidate||obs.Confidence<.6||
         !double.IsFinite(obs.IfOffsetHz)||!double.IsFinite(obs.SigmaHz)||
         context.CatUncertaintyHz>Math.Max(8,3*obs.SigmaHz))return;
      double anchor=anchored?anchorIfHz:centerNext?centerIfOffsetHz:
        burstAnchor??obs.IfOffsetHz;
      burstAnchor=anchor;
      SetBurstResidual(obs,context,coordinate+sign*(obs.IfOffsetHz-anchor));
    }

    private void ObserveBurstSpeech(AfcObservation obs,AfcObservationContext context,double coordinate)
    {
      bool linked=context.AllowSsbRelative&&obs.BurstKind==AfcBurstKind.RelativeCandidate&&
        burstReferenceUtc!=default&&obs.RelativeReferenceUtc==burstReferenceUtc&&
        obs.SampleUtc>burstReferenceUtc&&double.IsFinite(obs.IfOffsetHz)&&obs.SigmaHz<=15&&
        context.CatUncertaintyHz<=Math.Max(8,3*obs.SigmaHz);
      double residual=linked?burstResidual+coordinate-burstReferenceCoordinate+burstSign*obs.IfOffsetHz:coordinate;
      burstReferenceUtc=obs.SampleUtc;burstReferenceCoordinate=coordinate;
      if(linked)SetBurstResidual(obs,context,residual);
      else{burstResidual=coordinate;burstValid=false;}
    }

    private void SetBurstResidual(AfcObservation obs,AfcObservationContext context,double residual)
    {
      burstResidual=Math.Clamp(residual,-context.MaxCorrectionHz,context.MaxCorrectionHz);
      DateTime end=obs.WindowEndUtc==default?obs.SampleUtc:obs.WindowEndUtc;
      // Valid only for a fresh burst; keyed CW has ordinary inter-element gaps.
      burstObservedUtc=end;
      burstUntil=end.AddMilliseconds(obs.Mode==AfcSignalMode.CW?200:150);
      burstValid=true;
    }

    private AfcSoftwareIfTuning? TryBurstTuning(DateTime utc,double cat,double model,double modelRate)
    {
      if(!burstValid||utc<burstObservedUtc||utc>=burstUntil||utc<recoveryUntilUtc)return null;
      return new(utc,state.Mode,AfcSoftwareIfTuning.RemainingHz(burstSign,burstResidual,cat,model),
        burstSign*modelRate,burstUntil);
    }
  }
}
