using System;
using System.Numerics;

namespace SkyRoof.AFC
{
  // Comparative estimators for an acquired complex single-tone lane.
  // Quinn uses the original unpadded rectangular DFT coefficients;
  // applying the same formula to Hann/zero-padded bins is biased.
  public static class AfcCarrierEstimators
  {
    public static double QuinnSecond(Complex left,Complex peak,Complex right)
    {
      double power=peak.Magnitude*peak.Magnitude;
      if(power<=1e-18)return double.NaN;
      double ap=(right*Complex.Conjugate(peak)).Real/power;
      double am=(left*Complex.Conjugate(peak)).Real/power;
      if(Math.Abs(1-ap)<1e-12||Math.Abs(1-am)<1e-12)return double.NaN;
      double dp=-ap/(1-ap),dm=am/(1-am);
      static double Tau(double x)
      {
        double a=Math.Sqrt(2.0/3);
        return .25*Math.Log(3*x*x+6*x+1)-Math.Sqrt(6)/24*
          Math.Log((x+1-a)/(x+1+a));
      }
      return .5*(dp+dm)+Tau(dp*dp)-Tau(dm*dm);
    }

    // Kay 1989: optimal high-SNR adjacent phase-difference weights.
    // Requires a narrow lane with unambiguous phase increments.
    public static double Kay(ReadOnlySpan<Complex> samples,double rate)
    {
      int n=samples.Length;
      if(n<2)return double.NaN;
      double sum=0;
      for(int i=1;i<n;i++)
      {
        double weight=6.0*i*(n-i)/(n*((double)n*n-1));
        sum+=weight*AfcDspPrimitives.PhaseIncrement(samples[i]*Complex.Conjugate(samples[i-1]));
      }
      return rate*sum/Math.Tau;
    }

    // A bounded FLL-assisted type-II PLL on independent, contiguous prompt
    // integrations. This is an experiment, not a claim that a CW gap has
    // known phase. Missing/weak prompts reset the phase association.
    public static double FllPll(ReadOnlySpan<Complex> prompts,double promptRate,double minimumPower)
    {
      bool have=false,rateKnown=false;
      Complex previous=Complex.Zero;
      double phase=0,frequency=0,weighted=0,weight=0;
      foreach(var prompt in prompts)
      {
        double power=prompt.Magnitude*prompt.Magnitude;
        if(power<minimumPower){have=false;continue;}
        double measured=prompt.Phase;
        if(!have)
        {
          phase=measured;previous=prompt;have=true;rateKnown=false;
          continue;
        }
        double fll=AfcDspPrimitives.PhaseIncrement(prompt*Complex.Conjugate(previous))*promptRate/Math.Tau;
        if(!rateKnown){frequency=fll;phase=measured;rateKnown=true;}
        else
        {
          phase+=Math.Tau*frequency/promptRate;
          double error=Math.IEEERemainder(measured-phase,Math.Tau);
          phase+=.45*error;
          frequency+=.12*error*promptRate/Math.Tau+.20*(fll-frequency);
          frequency=Math.Clamp(frequency,-promptRate*.49,promptRate*.49);
        }
        previous=prompt;
        weighted+=frequency*power;weight+=power;
      }
      return weight>0?weighted/weight:double.NaN;
    }
  }
}
