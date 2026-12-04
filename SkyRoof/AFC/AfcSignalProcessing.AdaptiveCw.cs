using System;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    private DateTime lastAdaptiveCwUtc;

    private AfcObservation EstimateAdaptiveCw(Complex[] bb, DateTime utc,
      long generation, double expectedHz)
    {
      double rate = sampleRate / 2.0;
      DateTime recentCenter = utc.AddSeconds(Math.Max(0, bb.Length - 1024) / (2 * rate));
      AfcObservation best = new(AfcSignalMode.CW, recentCenter, generation, 0, 9999, 0, false);
      // 43/85/171/341/683 ms at the nominal 24 kHz complex sample rate.
      // A short reliable hypothesis takes precedence over inconsistent old energy.
      for (int count = 1024; count <= 16384 && count <= bb.Length; count *= 2)
      {
        var center = utc.AddSeconds((bb.Length - count) / (2 * rate));
        if (center <= lastAdaptiveCwUtc) continue;
        var candidate = EstimateCwCandidate(bb, count, center, generation, expectedHz);
        if (!candidate.HasAbsoluteReference) continue;
        if (!best.HasAbsoluteReference ||
            (Math.Abs(best.IfOffsetHz - candidate.IfOffsetHz) <= Math.Max(8, 3 * best.SigmaHz) &&
            candidate.SigmaHz < best.SigmaHz && candidate.Confidence >= best.Confidence - .12))
          best = candidate;
      }
      if (best.HasAbsoluteReference && best.SampleUtc > lastAdaptiveCwUtc)
        lastAdaptiveCwUtc = best.SampleUtc;
      return best with { WindowEndUtc = utc.AddSeconds(bb.Length / (2 * rate)) };
    }

    private AfcObservation EstimateCwCandidate(Complex[] bb, int count, DateTime utc,
      long generation, double expectedHz)
    {
      int nfft = count * 4;
      double rate = sampleRate / 2.0, bin = rate / nfft;
      var spec = new Complex[nfft];
      var window = new Complex[count];
      for (int i = 0; i < count; i++)
      {
        window[i] = bb[bb.Length - count + i] * (.5 - .5 * Math.Cos(2 * Math.PI * i / (count - 1)));
        spec[i] = window[i];
      }
      Fourier(spec);
      // Preserve the explicit operator-selected lane; multi-target wide search is P1.
      int lo = (int)Math.Ceiling((expectedHz - 55) / bin);
      int hi = (int)Math.Floor((expectedHz + 55) / bin);
      double peak = 0;
      int k = 0;
      for (int b = lo; b <= hi; b++)
      {
        double v = Power(spec, b);
        if (v > peak && v >= Power(spec, b - 1) && v >= Power(spec, b + 1))
        { peak = v; k = b; }
      }
      var invalid = new AfcObservation(AfcSignalMode.CW, utc, generation, 0, 9999, 0, false);
      if (peak <= 1e-18) return invalid;
      // A distant strong tone can create deterministic Hann sidelobes even
      // without receiver noise. Reject a candidate below -40 dBc of the
      // strongest peak in the usable IF, pending the multi-track estimator.
      double maximum = peak;
      int usable = Math.Min(nfft / 2 - 1, (int)(8000 / bin));
      for (int b = -usable; b <= usable; b++)
        maximum = Math.Max(maximum, Power(spec, b));
      if (peak < maximum * .0001) return invalid;
      double[] noise = new double[96];
      for (int i = 0; i < 48; i++)
      {
        // Independent DFT spacing rather than treating zero padding as evidence.
        int delta = 12 + 4 * i;
        noise[i] = Power(spec, k - delta);
        noise[i + 48] = Power(spec, k + delta);
      }
      double ratio = peak / Math.Max(1e-18, Median(noise) / Math.Log(2));
      if (ratio < 16) return invalid;
      for (int b = lo; b <= hi; b++)
        if (Math.Abs(b-k) > 8 && Power(spec,b) > .4 * peak &&
            Power(spec,b) >= Power(spec,b-1) && Power(spec,b) >= Power(spec,b+1))
          return invalid with { Ambiguous = true };

      // Local continuous-frequency maximum of the windowed periodogram.
      double left = (k-1)*bin, right = (k+1)*bin;
      const double g = .6180339887498949;
      double a = right-g*(right-left), bHz = left+g*(right-left);
      double pa = TonePower(window,a,rate), pb = TonePower(window,bHz,rate);
      for (int j=0;j<10;j++)
      {
        if (pa < pb)
        { left=a; a=bHz; pa=pb; bHz=left+g*(right-left); pb=TonePower(window,bHz,rate); }
        else
        { right=bHz; bHz=a; pb=pa; a=right-g*(right-left); pa=TonePower(window,a,rate); }
      }
      double hz = (left+right)/2;
      if (Math.Abs(hz-expectedHz)>55) return invalid;
      double sigma = Math.Max(.25, rate/count/Math.Sqrt(ratio));
      double confidence = Math.Clamp((10*Math.Log10(ratio)-5)/18,0,1);
      return new(AfcSignalMode.CW, utc, generation, hz, sigma, confidence, confidence>=.6,
        WindowSeconds: count / rate);
    }

    private static double TonePower(Complex[] window, double hz, double rate)
    {
      Complex step = Complex.FromPolarCoordinates(1,-2*Math.PI*hz/rate);
      Complex phase = Complex.One, sum = Complex.Zero;
      foreach (Complex value in window) { sum += value*phase; phase *= step; }
      return sum.Real*sum.Real + sum.Imaginary*sum.Imaginary;
    }
  }
}
