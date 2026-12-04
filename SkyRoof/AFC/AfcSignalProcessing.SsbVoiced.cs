using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    private readonly record struct HarmonicLine(double Hz,double Weight);
    private readonly record struct VoicedFit(double Offset,double Pitch,double Sigma,int Side);
    private VoicedFit? lastVoiced;

    private VoicedFit? EstimateVoicedWindow(Complex[] bb)
    {
      const int count=3072,fft=8192;
      double rate=sampleRate/2.0,bin=rate/fft;
      var fits=new List<VoicedFit>();
      for(int end=bb.Length;end>=Math.Max(count,bb.Length-8192+count);end-=2048)
      {
        var spec=new Complex[fft];
        for(int i=0;i<count;i++)
          spec[i]=bb[end-count+i]*(.5-.5*Math.Cos(2*Math.PI*i/(count-1)));
        Fourier(spec);
        var noise=new double[801];
        for(int i=0;i<noise.Length;i++)noise[i]=Power(spec,i-400);
        // Median over both AF sidebands is robust to a single SSB lane.
        double floor=Math.Max(1e-18,Median(noise)/Math.Log(2));
        var lines=new List<HarmonicLine>();
        int lo=(int)Math.Ceiling(250/bin),hi=(int)Math.Floor(2800/bin);
        for(int k=-hi;k<=hi;k++)
        {
          if(Math.Abs(k)<lo)continue;
          double v=Power(spec,k),a=Power(spec,k-1),b=Power(spec,k+1);
          if(v<10*floor||v<a||v<b)continue;
          double y0=Math.Log(Math.Max(a,1e-18)),y1=Math.Log(v),y2=Math.Log(Math.Max(b,1e-18));
          double d=y0-2*y1+y2;
          double frac=d< -1e-9?Math.Clamp(.5*(y0-y2)/d,-.5,.5):0;
          lines.Add(new((k+frac)*bin,Math.Min(4,Math.Log(v/floor))));
        }
        var positive=lines.Where(x=>x.Hz>0).OrderByDescending(x=>x.Weight).Take(18).ToArray();
        var negative=lines.Where(x=>x.Hz<0).OrderByDescending(x=>x.Weight).Take(18).ToArray();
        int side=positive.Sum(x=>x.Weight)>=negative.Sum(x=>x.Weight)?1:-1;
        var fit=FitHarmonics(side>0?positive:negative,side,ssbModuloConsensus);
        var periodic=EstimatePitchPhase(bb.AsSpan(end-count,count).ToArray(),rate,side);
        if(fit is { } lattice && periodic is { } phaseFit)
        {
          double difference=lattice.Offset-phaseFit.Offset;
          if(ssbModuloConsensus&&Math.Abs(lattice.Pitch-phaseFit.Pitch)<=Math.Max(3,.04*lattice.Pitch))
            difference=Math.IEEERemainder(difference,lattice.Pitch);
          if(Math.Abs(difference)<=10&&(!ssbModuloConsensus||
              Math.Abs(lattice.Pitch-phaseFit.Pitch)<=Math.Max(3,.04*lattice.Pitch)))fits.Add(lattice);
        }
        else if((fit ?? periodic) is { } vfit)fits.Add(vfit);
      }
      if(fits.Count<2)return null;
      return ssbModuloConsensus?ConsensusModuloVoiced(fits):ConsensusVoiced(fits);
    }

    private static VoicedFit? ConsensusVoiced(List<VoicedFit> fits)
    {
      // A single overconfident short frame must not select the modulo-pitch
      // branch. Evaluate all frame-supported branches before choosing one.
      var hypotheses=new List<(VoicedFit Fit,int Support)>();
      foreach(var anchor in fits)
      {
        var cluster=fits.Where(v=>v.Side==anchor.Side&&
          Math.Abs(v.Offset-anchor.Offset)<=Math.Max(8,2*Math.Sqrt(v.Sigma*v.Sigma+anchor.Sigma*anchor.Sigma)))
          .ToArray();
        if(cluster.Length<2)continue;
        double weight=cluster.Sum(v=>1/Math.Max(9,v.Sigma*v.Sigma));
        double offset=cluster.Sum(v=>v.Offset/Math.Max(9,v.Sigma*v.Sigma))/weight;
        double pitch=cluster.Average(v=>v.Pitch);
        double scatter=Math.Sqrt(cluster.Average(v=>Math.Pow(v.Offset-offset,2)));
        // 3072-sample frames with 2048 hop overlap. Do not credit them
        // as wholly independent measurements when reporting uncertainty.
        double sigma=Math.Max(3,Math.Sqrt(1.5/weight+scatter*scatter));
        if(sigma<=10&&Math.Abs(offset)<.40*pitch)
          hypotheses.Add((new(offset,pitch,sigma,anchor.Side),cluster.Length));
      }
      if(hypotheses.Count==0)return null;
      var best=hypotheses.OrderByDescending(x=>x.Support).ThenBy(x=>x.Fit.Sigma).First();
      if(hypotheses.Any(x=>x.Support==best.Support&&
          (x.Fit.Side!=best.Fit.Side||Math.Abs(x.Fit.Offset-best.Fit.Offset)>10)))return null;
      return best.Fit;
    }

    private readonly record struct ModuloHypothesis(double Offset,double Cost,int Support);

    // Offline experiment: a pitch-varying sequence supplies multiple modular
    // constraints. Do not identify the principal branch with an absolute CFO.
    // The +/-150 Hz hypothesis range is a benchmark prior, not a radio limit.
    private static VoicedFit? ConsensusModuloVoiced(List<VoicedFit> fits)
    {
      var hypotheses=new List<ModuloHypothesis>();
      foreach(int side in new[]{-1,1})
      {
        var lane=fits.Where(v=>v.Side==side).ToArray();
        if(lane.Length<2)continue;
        for(int offset=-150;offset<=150;offset++)
        {
          double cost=0;
          int support=0;
          foreach(var fit in lane)
          {
            double error=Math.IEEERemainder(offset-fit.Offset,fit.Pitch);
            double variance=Math.Max(9,fit.Sigma*fit.Sigma);
            if(Math.Abs(error)<=Math.Max(8,2*Math.Sqrt(variance)))support++;
            cost+=Math.Min(9,error*error/variance);
          }
          if(support>=2)hypotheses.Add(new(offset,cost,support));
        }
        var result=SelectModuloBranch(hypotheses,lane,side);
        if(result.HasValue)return result;
        hypotheses.Clear();
      }
      return null;
    }

    private static VoicedFit? SelectModuloBranch(List<ModuloHypothesis> hypotheses,VoicedFit[] lane,int side)
    {
      if(hypotheses.Count==0)return null;
      var best=hypotheses.OrderByDescending(v=>v.Support).ThenBy(v=>v.Cost).First();
      if(Math.Abs(best.Offset)>=145||hypotheses.Any(v=>v.Support==best.Support&&
          Math.Abs(v.Offset-best.Offset)>=15&&v.Cost<=best.Cost+4))return null;
      var support=lane.Select(v=>(Fit:v,Offset:best.Offset+
          Math.IEEERemainder(v.Offset-best.Offset,v.Pitch)))
        .Where(v=>Math.Abs(v.Offset-best.Offset)<=Math.Max(8,2*v.Fit.Sigma)).ToArray();
      if(support.Length<2)return null;
      double weight=support.Sum(v=>1/Math.Max(9,v.Fit.Sigma*v.Fit.Sigma));
      double offset=support.Sum(v=>v.Offset/Math.Max(9,v.Fit.Sigma*v.Fit.Sigma))/weight;
      double scatter=support.Average(v=>Math.Pow(v.Offset-offset,2));
      double sigma=Math.Max(3,Math.Sqrt(1.5/weight+scatter));
      return sigma<=10?new(offset,support.Average(v=>v.Fit.Pitch),sigma,side):null;
    }

    private static VoicedFit? FitHarmonics(HarmonicLine[] lines,int side,bool allowWrapped)
    {
      if(lines.Length<5)return null;
      double best=0,pitch=0,offset=0;
      double weight=lines.Sum(x=>x.Weight);
      for(double f0=70;f0<=320;f0+=1)
      {
        Complex z=Complex.Zero;
        foreach(var line in lines)z+=Complex.FromPolarCoordinates(line.Weight,2*Math.PI*line.Hz/f0);
        double b=z.Phase*f0/(2*Math.PI);
        var orders=lines.Where(x=>Math.Abs(x.Hz-b-Math.Round((x.Hz-b)/f0)*f0)<12)
          .Select(x=>(int)Math.Round((x.Hz-b)/f0)).Distinct().Order().ToArray();
        if(orders.Length<5)continue;
        int consecutive=orders.Zip(orders.Skip(1),(a,c)=>c-a).Count(d=>d==1);
        if(consecutive<2)continue;
        double score=z.Magnitude/weight;
        if(score>best+.006||(score>=best-.006&&f0>pitch))
        {best=score;pitch=f0;offset=b;}
      }
      if(best<.74||pitch<=0)return null;
      return RefineLattice(lines,side,pitch,offset,allowWrapped);
    }

    private static VoicedFit? RefineLattice(HarmonicLine[] lines,int side,double pitch,double offset,bool allowWrapped)
    {
      var selected=lines.Select(x=>(Line:x,Order:Math.Round((x.Hz-offset)/pitch)))
        .Where(x=>Math.Abs(x.Line.Hz-offset-x.Order*pitch)<12)
        .GroupBy(x=>x.Order).Select(g=>g.OrderByDescending(x=>x.Line.Weight).First()).ToArray();
      if(selected.Length<5||selected.Sum(x=>x.Line.Weight)<.65*lines.Sum(x=>x.Weight))return null;
      double w=selected.Sum(x=>x.Line.Weight);
      double m=selected.Sum(x=>x.Order*x.Line.Weight)/w;
      double hz=selected.Sum(x=>x.Line.Hz*x.Line.Weight)/w;
      double spread=selected.Sum(x=>x.Line.Weight*Math.Pow(x.Order-m,2));
      if(spread<10)return null;
      double slope=selected.Sum(x=>x.Line.Weight*(x.Order-m)*(x.Line.Hz-hz))/spread;
      double intercept=hz-slope*m;
      if(slope<70||slope>320||Math.Abs(slope-pitch)>3)return null;
      double variance=selected.Sum(x=>x.Line.Weight*Math.Pow(x.Line.Hz-intercept-slope*x.Order,2))/w;
      double sigma=Math.Max(2,Math.Sqrt(variance*(1+m*m*w/spread)/selected.Length));
      if(variance>36||sigma>10||(!allowWrapped&&Math.Abs(intercept)>.40*slope))return null;
      if(allowWrapped)intercept=Math.IEEERemainder(intercept,slope);
      return new(intercept,slope,sigma,side);
    }

    private AfcObservation? RelativeVoiced(VoicedFit? previous,VoicedFit? current,
      AfcObservation invalid,DateTime referenceUtc)
    {
      if(previous is not { } a||current is not { } b||a.Side!=b.Side)return null;
      double delta=b.Offset-a.Offset;
      double sigma=Math.Sqrt(a.Sigma*a.Sigma+b.Sigma*b.Sigma);
      // Relative lattice intercept remains ambiguous by integer pitch;
      // a short, operator-anchored displacement has a unique nearest branch.
      if(Math.Abs(delta)>=(ssbModuloConsensus?150:.40*Math.Min(a.Pitch,b.Pitch))||sigma>12)return null;
      return invalid with { IfOffsetHz=delta,SigmaHz=sigma,Confidence=.70,
        HasRelativeReference=true,RelativeReferenceUtc=referenceUtc,
        StatisticalOffsetHz=b.Offset,StatisticalSigmaHz=b.Sigma };
    }
  }
}
