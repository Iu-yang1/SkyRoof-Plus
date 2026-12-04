using System;

namespace SkyRoof.AFC
{
  public readonly record struct AfcResidualEstimate(DateTime Utc, double FrequencyHz,
    double RateHzPerSecond, double FrequencyVariance, double CrossCovariance, double RateVariance);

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
      double independentFraction=1,double gateSquared=16)
    {
      if (utc.Kind!=DateTimeKind.Utc || !double.IsFinite(residualHz) ||
          !double.IsFinite(sigmaHz) || sigmaHz<=0 ||
          !double.IsFinite(independentFraction) || independentFraction<=0 || independentFraction>1 ||
          !double.IsFinite(gateSquared) || gateSquared<=0 ||
          (state is { } previous && utc<=previous.Utc)) return false;
      double r=sigmaHz*sigmaHz/independentFraction;
      if (state is null)
      { state=new(utc,residualHz,0,r,0,initialRateVariance); return true; }
      if(Predict(utc) is not { } p) return false;
      double innovation=residualHz-p.FrequencyHz, variance=p.FrequencyVariance+r;
      double nis=innovation*innovation/variance;
      if (nis>gateSquared) return false;
      double k0=p.FrequencyVariance/variance,k1=p.CrossCovariance/variance,a=1-k0;
      // Joseph covariance update, with overlap-inflated measurement variance.
      state=new(utc,p.FrequencyHz+k0*innovation,p.RateHzPerSecond+k1*innovation,
        a*a*p.FrequencyVariance+k0*k0*r,
        a*(p.CrossCovariance-k1*p.FrequencyVariance)+k0*k1*r,
        p.RateVariance-2*k1*p.CrossCovariance+k1*k1*(p.FrequencyVariance+r));
      q=Math.Clamp(q*Math.Exp(.025*independentFraction*Math.Clamp(nis-1,-1,3)),
        initialQ/16,initialQ*64);
      return true;
    }
  }
}
