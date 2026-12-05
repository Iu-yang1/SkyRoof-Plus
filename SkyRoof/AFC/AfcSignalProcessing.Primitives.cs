using System;
using System.Numerics;
using System.Collections.Generic;

namespace SkyRoof.AFC
{
  // Phase-continuous signed complex oscillator; frequency and linear rate
  // update at block boundaries without resetting phase. Uses the existing
  // DopplerRamp arithmetic convention, with a managed portable core.
  public sealed class AfcComplexNco
  {
    private readonly double rate;
    private Complex phase=Complex.One,step=Complex.One,acceleration=Complex.One;
    private int samples;
    public AfcComplexNco(double sampleRate){rate=sampleRate;}
    public void SetFrequency(double hz,double hzPerSecond=0)
    {
      step=Complex.FromPolarCoordinates(1,-Math.Tau*(hz+hzPerSecond/(2*rate))/rate);
      acceleration=Complex.FromPolarCoordinates(1,-Math.Tau*hzPerSecond/(rate*rate));
    }
    public Complex Next()
    {
      Complex value=phase;
      phase*=step;step*=acceleration;
      if((++samples&4095)==0){phase/=phase.Magnitude;step/=step.Magnitude;}
      return value;
    }
    public void Reset(){phase=step=acceleration=Complex.One;samples=0;}
  }

  public readonly record struct AfcSoftwareIfTuning(DateTime Utc,AfcSignalMode Mode,
    double OffsetHz,double RateHzPerSecond,DateTime ValidUntilUtc=default)
  {
    public double At(DateTime utc)=>OffsetHz+RateHzPerSecond*(utc-Utc).TotalSeconds;
    public static double RemainingHz(int sign,double correctionHz,double actualCatHz,double modelRfHz)
      =>sign*(correctionHz-(actualCatHz-modelRfHz));
  }

  // Never apply a newer CAT coordinate retroactively to queued PCM.
  public sealed class AfcSoftwareIfTimeline
  {
    private readonly object sync=new();
    private readonly List<AfcSoftwareIfTuning> entries=new();
    public void Clear(){lock(sync)entries.Clear();}
    public void Record(AfcSoftwareIfTuning tuning)
    {
      lock(sync)
      {
        int i=entries.FindIndex(x=>x.Utc>=tuning.Utc);
        if(i<0)entries.Add(tuning);
        else if(entries[i].Utc==tuning.Utc)entries[i]=tuning;
        else entries.Insert(i,tuning);
        if(entries.Count>256)entries.RemoveRange(0,entries.Count-256);
      }
    }
    public AfcSoftwareIfTuning? At(DateTime utc,AfcSignalMode mode)
    {
      lock(sync)
        for(int i=entries.Count-1;i>=0;i--)
        {
          var t=entries[i];
          if(t.Utc>utc)continue;
          return t.Mode==mode&&(utc-t.Utc).TotalSeconds<=1.2&&
            (t.ValidUntilUtc==default||utc<t.ValidUntilUtc)?t:null;
        }
      return null;
    }
  }
}
