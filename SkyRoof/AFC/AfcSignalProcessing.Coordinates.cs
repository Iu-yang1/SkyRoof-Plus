using System;
using System.Collections.Generic;

namespace SkyRoof.AFC
{
  public readonly record struct AfcTrackingHint(DateTime Utc,double PredictedIfHz,double ReceiverCoordinateHz,
    double CoordinateRateHzPerSecond=0,double PredictionRateHzPerSecond=0)
  {
    public AfcTrackingHint Project(DateTime utc)
    {
      double dt=(utc-Utc).TotalSeconds;
      return this with { Utc=utc,ReceiverCoordinateHz=ReceiverCoordinateHz+CoordinateRateHzPerSecond*dt,
        PredictedIfHz=PredictedIfHz+PredictionRateHzPerSecond*dt };
    }
  }

  // Time-stamped CAT/model hints may arrive before or after a PCM callback.
  // Resolve the hint at the sampled end epoch, not at delivery/RPC time.
  public sealed class AfcTrackingHintTimeline
  {
    private readonly object sync=new();
    private readonly List<AfcTrackingHint> hints=new();
    public void Clear(){lock(sync)hints.Clear();}
    public void Record(AfcTrackingHint hint)
    {
      if(hint.Utc.Kind!=DateTimeKind.Utc)return;
      lock(sync)
      {
        int i=hints.FindIndex(x=>x.Utc>=hint.Utc);
        if(i<0)hints.Add(hint);
        else if(hints[i].Utc==hint.Utc)hints[i]=hint;
        else hints.Insert(i,hint);
        if(hints.Count>256)hints.RemoveRange(0,hints.Count-256);
      }
    }
    public AfcTrackingHint At(DateTime utc)
    {
      lock(sync)
      {
        for(int i=hints.Count-1;i>=0;i--)
        {
          var hint=hints[i];
          if(hint.Utc>utc)continue;
          if((utc-hint.Utc).TotalSeconds<=1.2)return hint.Project(utc);
          break;
        }
      }
      return new(utc,double.NaN,double.NaN);
    }

    // The history is expressed at actual readback epochs. A later read
    // may reveal an uncertain hardware transition, but may not replace
    // the earlier coordinate. Model slope is not a CAT step.
    public bool TryTranslate(DateTime sampleUtc,double windowSeconds,double sigmaHz,
      DateTime currentUtc,double currentCoordinate,out double? translation)
    {
      translation=null;
      lock(sync)
      {
        var sample=At(sampleUtc);
        if(!double.IsFinite(sample.ReceiverCoordinateHz)||!double.IsFinite(currentCoordinate))
          return false;
        double half=Math.Clamp(double.IsFinite(windowSeconds)?windowSeconds*.5:0,0,4);
        DateTime start=sampleUtc.AddSeconds(-half),end=sampleUtc.AddSeconds(half);
        for(int i=1;i<hints.Count;i++)
        {
          var a=hints[i-1];var b=hints[i];
          if(a.Utc>=end||b.Utc<=start)continue;
          if(!double.IsFinite(a.ReceiverCoordinateHz)||!double.IsFinite(b.ReceiverCoordinateHz))continue;
          double step=b.ReceiverCoordinateHz-a.Project(b.Utc).ReceiverCoordinateHz;
          if(Math.Abs(step)>Math.Max(8,3*sigmaHz))return true;
        }
        // Guard against a sample preceding the supplied current epoch by
        // more than the retained, bounded coordinate history.
        if(sampleUtc>currentUtc)return true;
        translation=currentCoordinate-sample.ReceiverCoordinateHz;
        return true;
      }
    }
  }
}
