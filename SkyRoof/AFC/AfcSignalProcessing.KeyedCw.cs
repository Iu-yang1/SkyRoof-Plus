using System;
using System.Linq;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    // Noncoherent integration of independent short spectra. A keyed burst
    // does not need a phase-continuous carrier throughout the long window.
    private AfcObservation EstimateKeyedCw(Complex[] bb,DateTime utc,long generation,
      double expectedHz,double halfWidth)
    {
      var shortAperture=EstimateKeyedCwScale(bb,utc,generation,expectedHz,halfWidth,2048);
      if(shortAperture.HasAbsoluteReference)return shortAperture;
      // Longer independent blocks collect more energy from slow keying
      // without assuming phase continuity between separate elements.
      var longAperture=EstimateKeyedCwScale(bb,utc,generation,expectedHz,halfWidth,4096);
      return longAperture.HasAbsoluteReference?longAperture:
        shortAperture.Ambiguous?shortAperture:longAperture;
    }

    private AfcObservation EstimateKeyedCwScale(Complex[] bb,DateTime utc,long generation,
      double expectedHz,double halfWidth,int count)
    {
      int nfft=count*4;
      int segments=Math.Min(18,bb.Length/count);
      double rate=sampleRate/2.0,bin=rate/nfft;
      var invalid=new AfcObservation(AfcSignalMode.CW,utc,generation,0,9999,0,false);
      if(segments<4)return invalid;
      int lo=(int)Math.Ceiling((expectedHz-halfWidth)/bin),hi=(int)Math.Floor((expectedHz+halfWidth)/bin);
      if(hi-lo<2)return invalid;
      var combined=new double[hi-lo+3];
      var all=new double[segments][];
      for(int segment=0;segment<segments;segment++)
      {
        var spectrum=new Complex[nfft];
        int offset=bb.Length-(segments-segment)*count;
        for(int j=0;j<count;j++)spectrum[j]=bb[offset+j]*(.5-.5*Math.Cos(2*Math.PI*j/(count-1)));
        Fourier(spectrum);
        var noise=new double[96];
        int c=(int)Math.Round(expectedHz/bin);
        for(int j=0;j<48;j++)
        {
          int d=(int)Math.Ceiling(halfWidth/bin)+12+j*4;
          noise[j]=Power(spectrum,c+d);noise[j+48]=Power(spectrum,c-d);
        }
        double floor=Math.Max(1e-18,Median(noise)/Math.Log(2));
        var values=all[segment]=new double[combined.Length];
        for(int k=0;k<values.Length;k++)
        {
          values[k]=Power(spectrum,lo+k-1)/floor;
          combined[k]+=values[k];
        }
      }
      int peak=1;
      for(int k=2;k<combined.Length-1;k++)if(combined[k]>combined[peak])peak=k;
      double sum=combined[peak];
      // Conservative gamma-tail concentration bound for summed independent
      // exponential noise; search-volume penalty for multiple bins.
      double t=Math.Log(Math.Max(2,combined.Length)*20000.0);
      if(sum<segments+Math.Sqrt(2*segments*t)+t)return invalid;
      if(all.Count(v=>v[peak]>=4)<2)return invalid;
      for(int k=1;k<combined.Length-1;k++)
        if(Math.Abs(k-peak)>8&&combined[k]>=.7*sum&&combined[k]>=combined[k-1]&&combined[k]>=combined[k+1])
          return invalid with { Ambiguous=true };
      double y0=Math.Log(Math.Max(1e-18,combined[peak-1])),y1=Math.Log(sum),
        y2=Math.Log(Math.Max(1e-18,combined[peak+1])),curvature=y0-2*y1+y2;
      double fraction=curvature< -1e-9?Math.Clamp(.5*(y0-y2)/curvature,-.5,.5):0;
      double hz=(lo+peak-1+fraction)*bin;
      if(Math.Abs(hz-expectedHz)>halfWidth)return invalid;
      double weighted=0,weight=0;
      for(int i=0;i<segments;i++)
      {
        double w=Math.Max(0,all[i][peak]-1);
        weighted+=w*(i+.5);weight+=w;
      }
      double centerIndex=bb.Length-segments*count+(weighted/Math.Max(weight,1e-12))*count;
      DateTime epoch=utc.AddSeconds((centerIndex-bb.Length/2.0)/rate);
      double support=2*Math.Max(bb.Length-centerIndex,centerIndex-(bb.Length-segments*count))/rate;
      return new(AfcSignalMode.CW,epoch,generation,hz,
        Math.Max(3,rate/count/Math.Sqrt(sum/segments)),.78,true,WindowSeconds:support);
    }
  }
}
