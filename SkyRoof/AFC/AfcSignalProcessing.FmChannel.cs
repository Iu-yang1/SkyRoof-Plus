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
      double floor=EstimateFmExpansionNoise(spectrum,bin,center,limit);
      int coreBins=(int)(2500/bin);
      double core=Math.Max(1e-18,Math.Min(left.Take(coreBins).Sum(),right.Take(coreBins).Sum())-coreBins*floor);
      double result=3000;
      for(int edge=3000;edge+500<=limit;edge+=500)
      {
        int lo=(int)(edge/bin),hi=Math.Min(sideBins+1,(int)((edge+500)/bin));
        double a=left.Skip(lo).Take(hi-lo).Sum(),b=right.Skip(lo).Take(hi-lo).Sum();
        int count=hi-lo;
        // Background noise is bilateral too. Require significant excess
        // energy, not merely raw power on both sides. Hann bins are
        // correlated, so use a conservative two-bin variance factor.
        double excess=Math.Min(a,b)-count*floor;
        if(excess<Math.Max(core*.015,3*floor*Math.Sqrt(2*count)))break;
        result=edge+500;
      }
      return result;
    }

    private static double EstimateFmExpansionNoise(Complex[] spectrum,double bin,double center,double limit)
    {
      var all=new System.Collections.Generic.List<double>();
      var reference=new System.Collections.Generic.List<double>();
      for(int k=-(int)(8000/bin);k<=(int)(8000/bin);k++)
      {
        double p=Power(spectrum,k);
        all.Add(p);
        if(Math.Abs(k*bin-center)>limit+400)reference.Add(p);
      }
      // Prefer reference bins beyond the widest candidate lane. If the
      // IF passband has insufficient outside bins, use a robust lower
      // quartile; exponential noise has Q25 = -ln(.75) times its mean.
      if(reference.Count>=32)return Math.Max(1e-18,Median(reference.ToArray())/Math.Log(2));
      all.Sort();
      return Math.Max(1e-18,all[all.Count/4]/-Math.Log(.75));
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
      // Robust raw spectrum noise estimate, before filtering. Excludes
      // candidate energy and the steep edge of the 12 kHz IF lowpass.
      var noise = new System.Collections.Generic.List<double>();
      double signal = 0;
      int signalBins = 0;
      double bandwidth = SelectFmHalfBandwidth(spectrum, bin, center);
      for (int k = -(int)(8000 / bin); k <= (int)(8000 / bin); k++)
      {
        double delta = Math.Abs(k * bin - center);
        double p = Power(spectrum, k);
        if (delta <= bandwidth) { signal += p; signalBins++; }
        else if (delta >= bandwidth + 400) noise.Add(p);
      }
      if (noise.Count < 32 || signalBins == 0)
        return new(AfcSignalMode.FM, utc, generation, center, 9999, 0, false);
      double floor = Math.Max(1e-16, Median(noise.ToArray()) / Math.Log(2));
      double quality = Math.Max(0, signal / signalBins / floor - 1);
      var channel = FilterChannel(MixChannel(bb,center,rate),LowPass(129,bandwidth,rate));
      var estimate = EstimateFmSingle(channel, utc, generation, quality);
      if(!estimate.HasAbsoluteReference && EstimateFmSymmetry(bb,utc,generation,center,bandwidth) is { } fallback)
        return fallback;
      return estimate with { IfOffsetHz = estimate.IfOffsetHz + center,
        WindowSeconds = channel.Length / rate };
    }
  }
}
