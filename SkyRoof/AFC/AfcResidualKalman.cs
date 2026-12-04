using System;

namespace SkyRoof.AFC
{
  public readonly record struct AfcResidualEstimate(DateTime Utc, double FrequencyHz,
    double RateHzPerSecond, double FrequencyVariance, double CrossCovariance, double RateVariance)
  {
    // Express the predicted state at the center of an older observation.
    public double FrequencyAtLag(double lag) => FrequencyHz-lag*RateHzPerSecond;
    public double VarianceAtLag(double lag) => Math.Max(0,FrequencyVariance-2*lag*CrossCovariance+lag*lag*RateVariance);
  }

  // Pure RF-coordinate estimator. The caller supplies time-aligned evidence.
  public sealed class AfcResidualKalman
  {
    private readonly double initialQ, initialRateVariance;
    private double q;
    private AfcResidualEstimate? state;
    public AfcResidualEstimate? Estimate => state;
    public double ProcessNoise => q;

    public AfcResidualKalman(double accelerationNoise = 4,double initialRateSigma=50)
    {
      if (!double.IsFinite(accelerationNoise) || accelerationNoise <= 0)
        throw new ArgumentOutOfRangeException(nameof(accelerationNoise));
      if(!double.IsFinite(initialRateSigma)||initialRateSigma<=0)
        throw new ArgumentOutOfRangeException(nameof(initialRateSigma));
      initialQ = q = accelerationNoise;
      initialRateVariance=initialRateSigma*initialRateSigma;
    }

    public void Reset() { state = null; q = initialQ; }

    public void TranslateFrequency(double deltaHz)
    {
      if (state is { } s && double.IsFinite(deltaHz)) state = s with { FrequencyHz = s.FrequencyHz + deltaHz };
    }

    public static double ResidualHz(double catRfHz, double measuredIfHz,
      double targetIfHz, int sign, double modelRfHz)
    {
      if (sign is not (1 or -1)) throw new ArgumentOutOfRangeException(nameof(sign));
      return (catRfHz-modelRfHz)+sign*(measuredIfHz-targetIfHz);
    }

    public AfcResidualEstimate? Predict(DateTime utc)
    {
      if (state is not { } s || utc < s.Utc) return null;
      double dt=(utc-s.Utc).TotalSeconds;
      return new(utc,s.FrequencyHz+dt*s.RateHzPerSecond,s.RateHzPerSecond,
        s.FrequencyVariance+2*dt*s.CrossCovariance+dt*dt*s.RateVariance+q*dt*dt*dt/3,
        s.CrossCovariance+dt*s.RateVariance+q*dt*dt/2,s.RateVariance+q*dt);
    }

    public bool Update(DateTime utc,double residualHz,double sigmaHz,
      double independentFraction=1,double gateSquared=16,double measurementLagSeconds=0)
    {
      if (utc.Kind!=DateTimeKind.Utc || !double.IsFinite(residualHz) ||
          !double.IsFinite(sigmaHz) || sigmaHz<=0 ||
          !double.IsFinite(independentFraction) || independentFraction<=0 || independentFraction>1 ||
          !double.IsFinite(gateSquared) || gateSquared<=0 ||
          !double.IsFinite(measurementLagSeconds) || measurementLagSeconds<0 ||
          (state is { } previous && utc<=previous.Utc)) return false;
      double lag=measurementLagSeconds;
      // Delayed aperture centers are measured through H=[1,-lag]. The
      // extra process term is a conservative allowance for motion within
      // the aperture-to-association interval; this is not an independent
      // out-of-sequence smoother for arbitrary historical observations.
      double r=sigmaHz*sigmaHz/independentFraction+q*lag*lag*lag/3;
      if (state is null)
      {
        state=new(utc,residualHz,0,r+lag*lag*initialRateVariance,
          lag*initialRateVariance,initialRateVariance);
        return true;
      }
      if(Predict(utc) is not { } p) return false;
      double innovation=residualHz-p.FrequencyAtLag(lag);
      double variance=p.VarianceAtLag(lag)+r;
      double nis=innovation*innovation/variance;
      if(nis>gateSquared)return false;
      double k0=(p.FrequencyVariance-lag*p.CrossCovariance)/variance;
      double k1=(p.CrossCovariance-lag*p.RateVariance)/variance;
      state=UpdateCovariance(p,lag,k0,k1,innovation,r);
      q=Math.Clamp(q*Math.Exp(.025*independentFraction*Math.Clamp(nis-1,-1,3)),
        initialQ/16,initialQ*64);
      return true;
    }

    private static AfcResidualEstimate UpdateCovariance(AfcResidualEstimate p,double lag,
      double k0,double k1,double innovation,double r)
    {
      // Joseph form for H=[1,-lag]; lag=0 preserves the ordinary RF update.
      double a=1-k0,b=k0*lag,c=-k1,d=1+k1*lag;
      double pp=p.FrequencyVariance,pr=p.CrossCovariance,rr=p.RateVariance;
      return new(p.Utc,p.FrequencyHz+k0*innovation,p.RateHzPerSecond+k1*innovation,
        a*a*pp+2*a*b*pr+b*b*rr+k0*k0*r,
        a*c*pp+(a*d+b*c)*pr+b*d*rr+k0*k1*r,
        c*c*pp+2*c*d*pr+d*d*rr+k1*k1*r);
    }
  }
}
