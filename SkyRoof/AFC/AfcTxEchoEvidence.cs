using System;

namespace SkyRoof.AFC
{
  public static class AfcTxEchoEvidence
  {
    // A measurement centered after key-down can still include pre-key PCM.
    // Retain the pre-key tone exclusion and the explicit operator selection.
    public static bool IsFreshTone(AfcObservation obs,DateTime keyedUtc,double? preKeyTone)
      =>obs.Mode==AfcSignalMode.CW&&obs.SampleUtc>=keyedUtc&&
        double.IsFinite(obs.WindowSeconds)&&obs.WindowSeconds>0&&
        obs.SampleUtc.AddSeconds(-obs.WindowSeconds*.5)>=keyedUtc&&
        !obs.Ambiguous&&obs.Confidence>=.6&&double.IsFinite(obs.IfOffsetHz)&&
        double.IsFinite(obs.SigmaHz)&&obs.SigmaHz>=0&&obs.SigmaHz<=20&&
        (!preKeyTone.HasValue||Math.Abs(preKeyTone.Value-obs.IfOffsetHz)>=15)&&
        (obs.HasAbsoluteReference||obs.BurstKind==AfcBurstKind.AbsoluteCandidate);

    public static bool IsConfirmed(AfcObservation obs)
      =>obs.BurstKind==AfcBurstKind.None&&obs.HasAbsoluteReference;
  }
}
