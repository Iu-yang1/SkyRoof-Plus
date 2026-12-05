using System;
using System.Numerics;
using System.Linq;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    // A selected FM lane gets its own DDC channel before discriminator
    // processing. Unselected FM retains the wide acquisition path.
    // Expand only for bilateral occupied energy connected to the selected
    // lane; a separate strong neighbor on one side does not widen it.
    private static double SelectFmHalfBandwidth(Complex[] spectrum,double bin,double center)
    {
      double limit=Math.Min(6500,8100-Math.Abs(center));
      if(limit<=3000) return Math.Max(1200,limit);
      int sideBins=(int)(limit/bin);
      var left=new double[sideBins+1]; var right=new double[sideBins+1];
      int c=(int)Math.Round(center/bin);
      for(int i=0;i<=sideBins;i++){left[i]=Power(spectrum,c-i);right[i]=Power(spectrum,c+i);}
      double core=Math.Max(1e-18,Math.Min(left.Take((int)(2500/bin)).Sum(),right.Take((int)(2500/bin)).Sum()));
      double result=3000;
      for(int edge=3000;edge+500<=limit;edge+=500)
      {
        int lo=(int)(edge/bin),hi=Math.Min(sideBins+1,(int)((edge+500)/bin));
        double a=left.Skip(lo).Take(hi-lo).Sum(),b=right.Skip(lo).Take(hi-lo).Sum();
        if(Math.Min(a,b)<core*.015)break;
        result=edge+500;
      }
      return result;
    }

    private AfcObservation EstimateSelectedFm(Complex[] bb, DateTime utc,
      long generation, double center)
    {
      double rate = sampleRate / 2.0;
      if (bb.Length < 4096 || Math.Abs(center) > 6800)
        return new(AfcSignalMode.FM, utc, generation, center, 9999, 0, false);
      const int n = 4096;
      var spectrum = new Complex[n];
      for (int i = 0; i < n; i++)
        spectrum[i] = bb[bb.Length - n + i] * (.5 - .5 * Math.Cos(2 * Math.PI * i / (n - 1)));
      Fourier(spectrum);
      double bin = rate / n;
      double bandwidth=SelectFmHalfBandwidth(spectrum,bin,center);
      var primary=EstimateFmBand(bb,utc,generation,center,(bandwidth,spectrum,bin),out bool usableBand);
      if(!usableBand)return primary;
      if(!primary.HasAbsoluteReference && EstimateFmSymmetry(bb,utc,generation,center,bandwidth) is { } fallback)
        return fallback;
      if(!fmMultiscale||primary.HasAbsoluteReference)return primary;
      // Offline comparison: reuse the same channel DDC/discriminator with
      // neighbouring bandwidths. Correlated hypotheses never count as
      // independent time confirmations or obtain a strong-confidence lock.
      double limit=Math.Min(6500,8100-Math.Abs(center));
      double narrow=Math.Max(1200,bandwidth-700),wide=Math.Min(limit,bandwidth+700);
      if(wide-narrow<600)return primary;
      var a=EstimateFmBand(bb,utc,generation,center,(narrow,spectrum,bin),out _);
      var b=EstimateFmBand(bb,utc,generation,center,(wide,spectrum,bin),out _);
      if(!a.HasAbsoluteReference||!b.HasAbsoluteReference||
         Math.Abs(a.IfOffsetHz-b.IfOffsetHz)>60||Math.Abs(a.IfOffsetHz-center)>1500||
         Math.Abs(b.IfOffsetHz-center)>1500)return primary;
      return a with { IfOffsetHz=(a.IfOffsetHz+b.IfOffsetHz)*.5,
        SigmaHz=Math.Max(Math.Max(a.SigmaHz,b.SigmaHz),Math.Abs(a.IfOffsetHz-b.IfOffsetHz)),
        Confidence=Math.Min(.55,Math.Min(a.Confidence,b.Confidence)) };
    }

    private AfcObservation EstimateFmBand(Complex[] bb,DateTime utc,long generation,
      double center,(double Bandwidth,Complex[] Spectrum,double Bin) band,out bool usableBand)
    {
      var (bandwidth,spectrum,bin)=band;
      double rate=sampleRate/2.0;
      // Robust raw spectrum noise estimate, before filtering.
      var noise=new System.Collections.Generic.List<double>();
      double signal=0;
      int signalBins=0;
      for (int k = -(int)(8000 / bin); k <= (int)(8000 / bin); k++)
      {
        double delta = Math.Abs(k * bin - center);
        double p = Power(spectrum, k);
        if (delta <= bandwidth) { signal += p; signalBins++; }
        else if (delta >= bandwidth + 400) noise.Add(p);
      }
      usableBand=noise.Count>=32&&signalBins>0;
      if (!usableBand)
        return new(AfcSignalMode.FM, utc, generation, center, 9999, 0, false);
      double floor = Math.Max(1e-16, Median(noise.ToArray()) / Math.Log(2));
      double quality = Math.Max(0, signal / signalBins / floor - 1);
      var channel = FilterChannel(MixChannel(bb,center,rate),LowPass(129,bandwidth,rate));
      var estimate = EstimateFmSingle(channel, utc, generation, quality);
      return estimate with { IfOffsetHz = estimate.IfOffsetHz + center,
        WindowSeconds = channel.Length / rate };
    }
  }
}
