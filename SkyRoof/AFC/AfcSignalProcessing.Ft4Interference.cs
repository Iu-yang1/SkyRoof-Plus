using System;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    // Orthogonalize a selected Costas tone against a physically distinct
    // dominant tone. A finite rectangular symbol aperture leaks adjacent
    // carriers into the selected matched filter; a high correlation alone
    // is therefore not independent evidence when that neighbor dominates.
    private bool VerifyFt4LaneEvidence(Ft4NarrowWindow window,Ft4Match match,double cfo)
    {
      int inset=window.Symbol/4,width=window.Symbol-2*inset;
      double noise=Ft4MatchedNoise(window.Data,window.Rate,width);
      Complex coherent=Complex.Zero;
      int removed=0;
      for(int j=0;j<4;j++)
      {
        int tone=Ft4Costas[match.Group][j];
        int start=match.Start+j*window.Symbol+inset;
        var samples=window.Data.AsSpan(start,width);
        double hz=cfo+match.Axis*tone/.048;
        var projection=ProjectFt4Symbol(samples,hz,window.Rate);
        var adjacent=FindFt4Adjacent(samples,window.Rate,cfo,match.Axis,hz,projection);
        var conditioned=RemoveFt4Projection(projection,adjacent,samples.Length,hz,window.Rate);
        if(adjacent.Power>Math.Max(16*noise,1.2*SquaredMagnitude(conditioned)))
        {
          projection=conditioned;
          removed++;
        }
        coherent+=projection*Complex.FromPolarCoordinates(1,-2*Math.PI*
          (cfo*j*window.Symbol/window.Rate+match.Axis*tone*inset/(double)window.Symbol));
      }
      // The old matched-filter significance threshold remains in force.
      // Only activate the additional residual test when more than one
      // symbol contains a dominant resolved out-of-lane component.
      return removed<2 || SquaredMagnitude(coherent)/4>=16*noise;
    }

    private readonly record struct Ft4Adjacent(double Hz,Complex Projection,double Power);

    private static Ft4Adjacent FindFt4Adjacent(ReadOnlySpan<Complex> samples,double rate,
      double cfo,int axis,double wantedHz,Complex wanted)
    {
      double low=Math.Min(cfo,cfo+axis*3/.048)-5;
      double high=Math.Max(cfo,cfo+axis*3/.048)+5;
      var target=new Ft4Adjacent(wantedHz,wanted,SquaredMagnitude(wanted));
      var best=new Ft4Adjacent(0,Complex.Zero,0);
      for(int step=-50;step<=50;step++)
      {
        double hz=step*5;
        if((hz>=low&&hz<=high)||Math.Abs(hz-wantedHz)<25)continue;
        var p=ProjectFt4Symbol(samples,hz,rate);
        double power=SquaredMagnitude(RemoveFt4Projection(p,target,samples.Length,hz,rate));
        if(power>best.Power)best=new(hz,p,power);
      }
      if(best.Power<=0)return best;
      double coarse=best.Hz;
      for(int k=-4;k<=4;k++)
      {
        double hz=coarse+k;
        if((hz>=low&&hz<=high)||Math.Abs(hz-wantedHz)<25)continue;
        var p=ProjectFt4Symbol(samples,hz,rate);
        double power=SquaredMagnitude(RemoveFt4Projection(p,target,samples.Length,hz,rate));
        if(power>best.Power)best=new(hz,p,power);
      }
      return best;
    }

    private static Complex RemoveFt4Projection(Complex wanted,Ft4Adjacent adjacent,int count,
      double wantedHz,double rate)
    {
      if(adjacent.Power<=0)return wanted;
      double angle=2*Math.PI*(adjacent.Hz-wantedHz)/rate;
      double denominator=Math.Sin(angle/2);
      if(Math.Abs(denominator)<1e-12)return wanted;
      Complex correlation=Complex.FromPolarCoordinates(1,angle*(count-1)/2)*
        (Math.Sin(count*angle/2)/(count*denominator));
      // The normalized orthogonal matched filter retains the white-noise
      // variance of the original projection. It does not claim additional
      // independent samples or artificially increase matched-filter SNR.
      double norm=Math.Sqrt(Math.Max(1e-9,1-SquaredMagnitude(correlation)));
      return (wanted-correlation*adjacent.Projection)/norm;
    }

    private static Complex ProjectFt4Symbol(ReadOnlySpan<Complex> samples,double hz,double rate)
    {
      Complex step=Complex.FromPolarCoordinates(1,-2*Math.PI*hz/rate);
      Complex sum=Complex.Zero,osc=Complex.One;
      foreach(var x in samples){sum+=x*osc;osc*=step;}
      return sum;
    }

    private static double SquaredMagnitude(Complex value)=>value.Real*value.Real+value.Imaginary*value.Imaginary;
  }
}
