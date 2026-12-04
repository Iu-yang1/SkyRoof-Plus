using System;
using System.Numerics;
using System.Collections.Generic;
using System.Linq;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    // For x(t)=sum a_k exp(i2pi(k*f0+CFO)*t), R(1/f0) has
    // phase 2pi*CFO/f0, independent of the harmonic amplitudes.
    // Real speech is only locally periodic; quantify coherence and
    // require consistency at the second pitch period. This yields a
    // modulo-pitch hypothesis, never an absolute RF observation.
    private VoicedFit? EstimatePitchPhase(Complex[] frame,double rate,int side)
    {
      double center=1500*side;
      int decimation=Math.Max(1,(int)Math.Round(rate/6000));
      double fs=rate/decimation;
      var z=FilterChannel(MixChannel(frame,center,rate),LowPass(97,1350,rate),decimation);
      int min=(int)Math.Floor(fs/320),max=(int)Math.Ceiling(fs/70);
      if(z.Length<4*max)return null;
      var corr=new Complex[2*max+4];
      for(int lag=1;lag<corr.Length;lag++)
      {
        Complex sum=Complex.Zero;
        double a=0,b=0;
        for(int i=lag;i<z.Length;i++)
        {
          Complex x=z[i],y=z[i-lag];
          sum+=x*Complex.Conjugate(y);
          a+=x.Real*x.Real+x.Imaginary*x.Imaginary;
          b+=y.Real*y.Real+y.Imaginary*y.Imaginary;
        }
        corr[lag]=sum/Math.Sqrt(Math.Max(1e-18,a*b));
      }
      var candidates=new List<(double Lag,double Quality)>();
      for(int lag=min;lag<=max;lag++)
      {
        double l=corr[lag-1].Magnitude,m=corr[lag].Magnitude,r=corr[lag+1].Magnitude;
        if(m<.48||m<l||m<r)continue;
        double curve=l-2*m+r;
        if(curve>=-1e-6)continue;
        double fine=lag+Math.Clamp(.5*(l-r)/curve,-.5,.5);
        var second=InterpolateCorrelation(corr,2*fine);
        if(second.Magnitude<.30)continue;
        var first=InterpolateCorrelation(corr,fine);
        double mismatch=Math.Abs((second*Complex.Conjugate(first*first)).Phase);
        if(mismatch>.65)continue;
        candidates.Add((fine,m*Math.Sqrt(second.Magnitude)*Math.Exp(-.5*mismatch*mismatch)));
      }
      if(candidates.Count==0)return null;
      double best=candidates.Max(x=>x.Quality);
      // Prefer the earliest near-optimal fundamental, not its multiples.
      var chosen=candidates.Where(x=>x.Quality>=.90*best).OrderBy(x=>x.Lag).First();
      double pitch=fs/chosen.Lag;
      var phase=InterpolateCorrelation(corr,chosen.Lag)*
        Complex.FromPolarCoordinates(1,2*Math.PI*center*chosen.Lag/fs);
      double offset=phase.Phase*pitch/(2*Math.PI);
      if((!ssbModuloConsensus&&Math.Abs(offset)>=.40*pitch)||chosen.Quality<.35)return null;
      // Phase scatter is measured by comparing the first and second period.
      var secondPhase=InterpolateCorrelation(corr,2*chosen.Lag)*
        Complex.FromPolarCoordinates(1,4*Math.PI*center*chosen.Lag/fs);
      double disagreement=Math.Abs((secondPhase*Complex.Conjugate(phase*phase)).Phase)*pitch/(4*Math.PI);
      double sigma=Math.Max(3,Math.Sqrt(disagreement*disagreement+Math.Pow((1-chosen.Quality)*8,2)));
      return sigma<=10?new(offset,pitch,sigma,side):null;
    }

    private static Complex InterpolateCorrelation(Complex[] values,double lag)
    {
      int i=(int)Math.Floor(lag);
      double fraction=lag-i;
      return values[i]*(1-fraction)+values[i+1]*fraction;
    }
  }
}
