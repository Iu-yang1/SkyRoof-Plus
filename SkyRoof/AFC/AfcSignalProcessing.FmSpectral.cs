using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    private readonly record struct FmSymmetry(double Offset,double Quality);
    private AfcObservation? EstimateFmSymmetry(Complex[] bb,DateTime utc,long generation,double center,double bandwidth)
    {
      const int n=4096;
      int frames=Math.Min(4,bb.Length/n);
      if(frames<2)return null;
      double rate=sampleRate/2.0,bin=rate/n;
      var estimates=new List<FmSymmetry>();
      var spectra=new List<Complex[]>();
      for(int frame=0;frame<frames;frame++)
      {
        var spec=new Complex[n];
        int offset=bb.Length-(frame+1)*n;
        for(int i=0;i<n;i++)spec[i]=bb[offset+i]*(.5-.5*Math.Cos(2*Math.PI*i/(n-1)));
        Fourier(spec);
        spectra.Add(spec);
        var estimate=FitFmSymmetry(b=>Power(spec,b),bin,center,bandwidth,Math.Log(2));
        if(estimate is { } result)estimates.Add(result);
      }
      var consistent=ConsistentFmFits(estimates,frames);
      // The individual Hann periodograms are very noisy near threshold.
      // If four disjoint blocks are present, use two independent two-block
      // Welch averages. A single pooled spectrum is not independent evidence.
      if(consistent.Length==0&&spectra.Count==4)
      {
        estimates.Clear();
        for(int i=0;i<4;i+=2)
        {
          var a=spectra[i];var b=spectra[i+1];
          var fit=FitFmSymmetry(k=>(Power(a,k)+Power(b,k))*.5,bin,center,bandwidth,.839173495);
          if(fit is { } value)estimates.Add(value);
        }
        consistent=ConsistentFmFits(estimates,2);
      }
      // Preserve the established +/-250 Hz path; only on its failure
      // search a wider residual interval using the same two independent
      // Welch averages. This extends acquisition, not the allowed error.
      if(consistent.Length==0&&spectra.Count==4)
      {
        estimates.Clear();
        for(int i=0;i<4;i+=2)
        {
          var a=spectra[i];var b=spectra[i+1];
          var fit=FitFmSymmetry(k=>(Power(a,k)+Power(b,k))*.5,bin,center,bandwidth,.839173495,750);
          if(fit is { } value)estimates.Add(value);
        }
        consistent=ConsistentFmFits(estimates,2);
      }
      if(consistent.Length==0&&spectra.Count==4)
        consistent=FitRobustFmPairs(spectra,bin,center);
      if(consistent.Length==0)return null;
      double average=consistent.Average(x=>x.Offset);
      double scatter=Math.Sqrt(consistent.Average(x=>Math.Pow(x.Offset-average,2)));
      DateTime end=utc.AddSeconds(bb.Length/(2*rate));
      DateTime epoch=end.AddSeconds(-frames*n/(2*rate));
      return new(AfcSignalMode.FM,epoch,generation,average,Math.Max(18,scatter+12),
        Math.Min(.55,.28+.27*consistent.Average(x=>x.Quality)),true,
        WindowSeconds:frames*n/rate,WindowEndUtc:end);
    }

    private static FmSymmetry[] ConsistentFmFits(List<FmSymmetry> estimates,int independentFrames)
    {
      if(estimates.Count<2)return Array.Empty<FmSymmetry>();
      double hz=Median(estimates.Select(x=>x.Offset).ToArray());
      var consistent=estimates.Where(x=>Math.Abs(x.Offset-hz)<=45).ToArray();
      return consistent.Length>=2&&consistent.Length*2>independentFrames
        ?consistent:Array.Empty<FmSymmetry>();
    }

    private static FmSymmetry? FitFmSymmetry(Func<int,double> power,double bin,double center,double bandwidth,double medianToMeanRatio,int searchHz=250)
    {
      int middle=(int)Math.Round(center/bin);
      int radius=(int)Math.Floor(Math.Min(bandwidth-350,6500)/bin);
      int search=(int)Math.Round(searchHz/bin);
      if(radius<2*search)return null;
      var reference=new List<double>();
      int limit=(int)(8000/bin);
      for(int b=-limit;b<=limit;b++)
        if(Math.Abs(b-middle)*bin>bandwidth+400)reference.Add(power(b));
      if(reference.Count<32)return null;
      double floor=Math.Max(1e-18,Median(reference.ToArray())/medianToMeanRatio);
      double excess=0,moment=0;
      for(int k=-radius;k<=radius;k++)
      {
        double p=power(middle+k)-floor;
        excess+=p;moment+=p*k*bin;
      }
      // Noise-only spectra have no significant excess integrated energy.
      if(excess<8*floor*Math.Sqrt(2*radius+1))return null;
      double centroid=moment/excess;
      if(Math.Abs(centroid)>searchHz+50)return null;
      double best=0;
      int peak=0;
      var scores=new double[2*search+1];
      for(int shift=-search;shift<=search;shift++)
      {
        double cross=0,energy=0;
        for(int k=0;k<=radius-search;k++)
        {
          double l=Math.Max(0,power(middle+shift-k)-1.5*floor);
          double r=Math.Max(0,power(middle+shift+k)-1.5*floor);
          cross+=2*l*r;energy+=l*l+r*r;
        }
        double score=cross/Math.Max(1e-18,energy);
        scores[shift+search]=score;
        double ranked=score*Math.Exp(-.5*Math.Pow((shift*bin-centroid)/120,2));
        if(ranked>best){best=ranked;peak=shift;}
      }
      if(best<.65||Math.Abs(peak)==search||Math.Abs(peak*bin-centroid)>100)return null;
      double main=scores[peak+search];
      double competitor=Enumerable.Range(0,scores.Length).Where(i=>Math.Abs(i-peak-search)*bin>60)
        .Select(i=>scores[i]*Math.Exp(-.5*Math.Pow(((i-search)*bin-centroid)/120,2))).DefaultIfEmpty(0).Max();
      if(best-competitor<.06)return null;
      double left=scores[peak+search-1],right=scores[peak+search+1],curve=left-2*main+right;
      double frac=curve< -1e-8?Math.Clamp(.5*(left-right)/curve,-.5,.5):0;
      return new((middle+peak+frac)*bin,best);
    }
  }
}
