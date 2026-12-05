using System;
using System.Linq;
using System.Numerics;
using System.Collections.Generic;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    private DateTime lastSsbUtc,lastVoicedUtc;

    private AfcObservation EstimateSsbRelative(Complex[] bb, DateTime utc, long generation)
    {
      const int n=8192, halfBins=1024;
      double rate=sampleRate/2.0,bin=rate/n;
      DateTime end=utc.AddSeconds(bb.Length/(2*rate));
      DateTime center=end.AddSeconds(-n/(2*rate));
      var invalid=new AfcObservation(AfcSignalMode.SSB,center,generation,0,9999,0,false,
        WindowSeconds:n/rate,WindowEndUtc:end);
      if(bb.Length<n)return invalid;
      var spec=new Complex[n];
      for(int i=0;i<n;i++)spec[i]=bb[bb.Length-n+i]*(.5-.5*Math.Cos(2*Math.PI*i/(n-1)));
      Fourier(spec);
      var profile=new double[2*halfBins+1];
      var powers=new double[profile.Length];
      for(int k=-halfBins;k<=halfBins;k++)powers[k+halfBins]=Power(spec,k);
      double floor=Math.Max(1e-18,Median(powers)/Math.Log(2));
      int profileIndex=0;
      foreach(double power in powers)profile[profileIndex++]=Math.Log(1+Math.Max(0,power/floor-2));
      // Voiced harmonic structure supplies a modulo-pitch statistical
      // hypothesis, not an absolute carrier reference.
      var harmonic=EstimateSsbHarmonic(powers,halfBins,bin,floor);
      invalid=invalid with { StatisticalOffsetHz=harmonic.Offset,StatisticalSigmaHz=harmonic.Sigma };
      var voiced=ssbVoicedFallback?EstimateVoicedWindow(bb):null;
      var previous=lastSsbSpectrum;
      DateTime referenceUtc=lastSsbUtc;
      bool fresh=previous!=null&&lastSsbGeneration==generation&&center>lastSsbUtc&&
        (center-lastSsbUtc).TotalSeconds<=1.0;
      bool signalPresent=powers.Max()>=12*floor||voiced.HasValue;
      lastSsbSpectrum=signalPresent?profile:null;
      lastSsbGeneration=generation;lastSsbUtc=center;
      var fallback=TrackVoicedReference(voiced,invalid,referenceUtc,signalPresent);
      if(!fresh||!signalPresent||previous==null)return ssbVoicedBridge?fallback??invalid:invalid;
      var scores=new double[101];
      for(int shift=-50;shift<=50;shift++)
      {
        double cross=0,a=0,b=0;
        for(int k=60;k<profile.Length-60;k++)
        {
          double x=previous[k],y=profile[k+shift];
          cross+=x*y;a+=x*x;b+=y*y;
        }
        scores[shift+50]=cross/Math.Sqrt(Math.Max(1e-15,a*b));
      }
      int best=Array.IndexOf(scores,scores.Max());
      double peak=scores[best];
      double runner=Enumerable.Range(0,scores.Length).Where(i=>Math.Abs(i-best)>4).Max(i=>scores[i]);
      if(best==0||best==100||peak<.75||peak-runner<.025)return fallback ?? invalid;
      double curvature=scores[best-1]-2*peak+scores[best+1];
      double fraction=curvature< -1e-8?Math.Clamp(.5*(scores[best-1]-scores[best+1])/curvature,-.5,.5):0;
      var spectral=invalid with { IfOffsetHz=(best-50+fraction)*bin,
        SigmaHz=Math.Max(bin,bin/Math.Sqrt(Math.Max(.01,-curvature))),
        Confidence=Math.Clamp((peak-.65)/.35,0,1),HasRelativeReference=true,
        RelativeReferenceUtc=referenceUtc };
      return fallback is { } candidate && spectral.Confidence<.6 &&
        Math.Abs(candidate.IfOffsetHz-spectral.IfOffsetHz)<=Math.Max(10,spectral.SigmaHz)
        ? candidate : spectral;
    }

    private AfcObservation? TrackVoicedReference(VoicedFit? voiced,AfcObservation observation,
      DateTime previousSpectrumUtc,bool signalPresent)
    {
      var previous=lastVoiced;
      DateTime epoch=ssbVoicedBridge?lastVoicedUtc:previousSpectrumUtc;
      if(!ssbVoicedBridge||voiced.HasValue||!signalPresent||
          (observation.SampleUtc-lastVoicedUtc).TotalSeconds>.375)
      {
        lastVoiced=voiced;
        lastVoicedUtc=voiced.HasValue?observation.SampleUtc:default;
      }
      if(ssbVoicedBridge&&(epoch==default||(observation.SampleUtc-epoch).TotalSeconds is <=0 or >.375))
        return null;
      return RelativeVoiced(previous,voiced,observation,epoch);
    }

    private static (double Offset,double Sigma) EstimateSsbHarmonic(double[] p,int center,double bin,double floor)
    {
      var peaks=new List<(double F,double Weight)>();
      for(int i=1;i<p.Length-1;i++)
      {
        double f=(i-center)*bin;
        if(Math.Abs(f)<250||Math.Abs(f)>2800||p[i]<16*floor||p[i]<=p[i-1]||p[i]<=p[i+1])continue;
        double a=Math.Log(Math.Max(1e-18,p[i-1])),b=Math.Log(p[i]),c=Math.Log(Math.Max(1e-18,p[i+1]));
        double d=a-2*b+c;
        if(d< -1e-9)f+=Math.Clamp(.5*(a-c)/d,-.5,.5)*bin;
        peaks.Add((f,Math.Log(p[i]/floor)));
      }
      var pos=peaks.Where(x=>x.F>0).ToArray();var neg=peaks.Where(x=>x.F<0).ToArray();
      var lane=(pos.Sum(x=>x.Weight)>=neg.Sum(x=>x.Weight)?pos:neg)
        .OrderByDescending(x=>x.Weight).Take(16).ToArray();
      if(lane.Length<5)return(double.NaN,double.NaN);
      double best=0,pitch=0,offset=0;
      for(double f0=70;f0<=320;f0+=.5)
      {
        if(lane.Select(x=>Math.Round(x.F/f0)).Distinct().Count()<5)continue;
        Complex z=Complex.Zero;double w=0;
        foreach(var line in lane){z+=Complex.FromPolarCoordinates(line.Weight,2*Math.PI*line.F/f0);w+=line.Weight;}
        double score=z.Magnitude/w;
        // Prefer the largest supported fundamental over subharmonics.
        if(score>best+.008||(score>=best-.008&&f0>pitch))
        {best=score;pitch=f0;offset=z.Phase*f0/(2*Math.PI);}
      }
      if(best<.90||pitch<=0)return(double.NaN,double.NaN);
      double variance=lane.Average(x=>Math.Pow(x.F-offset-Math.Round((x.F-offset)/pitch)*pitch,2));
      return(offset,Math.Max(bin,Math.Sqrt(variance)));
    }
  }
}
