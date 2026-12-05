using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    // Fallback for overlapping broad FM and a narrower strong neighbor.
    // Log power and truncated mirror loss avoid a few large spectral
    // lines dominating the ordinary squared-energy symmetry statistic.
    private static FmSymmetry[] FitRobustFmPairs(List<Complex[]> spectra,double bin,double center)
    {
      var fits=new List<FmSymmetry>();
      for(int i=0;i<4;i+=2)
        if(FitRobustFmSpectrum(spectra[i],spectra[i+1],bin,center) is { } fit)fits.Add(fit);
      return ConsistentFmFits(fits,2);
    }

    private readonly record struct FmMirrorScore(int Shift,double Loss,double Coverage);

    private static FmSymmetry? FitRobustFmSpectrum(Complex[] first,Complex[] second,double bin,double center)
    {
      int limit=(int)Math.Floor(8000/bin),middle=(int)Math.Round(center/bin);
      int search=(int)Math.Round(750/bin);
      int radius=(int)Math.Floor(Math.Min(5300,8000-Math.Abs(center)-750)/bin);
      if(radius*bin<3000)return null;
      var profile=FmLogPower(first,second,limit);
      var scores=new List<FmMirrorScore>();
      for(int shift=-search;shift<=search;shift+=2)
      {
        var score=ScoreFmMirror(profile,limit+middle+shift,shift,radius,bin);
        if(score.HasValue)scores.Add(score.Value);
      }
      if(scores.Count==0)return null;
      var best=scores.OrderBy(x=>x.Loss).First();
      if(best.Loss>.65||Math.Abs(best.Shift)>=search-1)return null;
      double runner=scores.Where(x=>Math.Abs(x.Shift-best.Shift)*bin>60)
        .Select(x=>x.Loss).DefaultIfEmpty(double.PositiveInfinity).Min();
      if(runner-best.Loss<.025)return null;
      return new((middle+best.Shift)*bin,Math.Clamp(1-best.Loss,0,1));
    }

    private static double[] FmLogPower(Complex[] first,Complex[] second,int limit)
    {
      var values=new double[2*limit+1];
      var weights=Enumerable.Range(-8,17).Select(k=>Math.Exp(-k*k/8.0)).ToArray();
      double normalization=weights.Sum();
      for(int k=-limit;k<=limit;k++)
      {
        double sum=0;
        for(int j=-8;j<=8;j++)
          sum+=weights[j+8]*(Power(first,k+j)+Power(second,k+j))*.5;
        values[k+limit]=sum/normalization;
      }
      var ordered=(double[])values.Clone();Array.Sort(ordered);
      double floor=Math.Max(1e-18,ordered[(int)(.25*(ordered.Length-1))]/.78);
      for(int i=0;i<values.Length;i++)values[i]=Math.Log(1+Math.Max(0,values[i]/floor-1));
      return values;
    }

    private static FmMirrorScore? ScoreFmMirror(double[] profile,int center,int shift,int radius,double bin)
    {
      int active=0,paired=0;
      double loss=0;
      for(int k=(int)Math.Round(100/bin);k<=radius;k+=4)
      {
        if(center-k<0||center+k>=profile.Length)continue;
        double l=profile[center-k],r=profile[center+k];
        if(l+r<=1)continue;
        active++;
        if(Math.Min(l,r)>.75)paired++;
        loss+=Math.Min(1,Math.Pow(l-r,2));
      }
      if(active==0||paired<10||paired/(double)active<.32)return null;
      return new(shift,loss/active,paired/(double)active);
    }
  }
}
