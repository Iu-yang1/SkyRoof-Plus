using System;
using System.Numerics;

namespace SkyRoof.AFC
{
  public sealed partial class AfcSignalProcessing
  {
    // A selected FM lane gets its own DDC channel before discriminator
    // processing. Unselected FM retains the wide acquisition path.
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
      const double bandwidth = 3000;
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
      var shifted = new Complex[bb.Length];
      Complex phase = Complex.One;
      Complex step = Complex.FromPolarCoordinates(1, -2 * Math.PI * center / rate);
      for (int i = 0; i < bb.Length; i++)
      { shifted[i] = bb[i] * phase; phase *= step; }
      // Narrow FM (2.5 kHz deviation class); wider overlapping signals
      // remain on the unselected/legacy wide path until measured bandwidth
      // selection is implemented. No claim of separating co-channel FM.
      double[] filter = LowPass(129, bandwidth, rate);
      var channel = new Complex[shifted.Length - filter.Length + 1];
      for (int i = 0; i < channel.Length; i++)
      {
        Complex sum = Complex.Zero;
        for (int k = 0; k < filter.Length; k++) sum += shifted[i + k] * filter[k];
        channel[i] = sum;
      }
      var estimate = EstimateFmSingle(channel, utc, generation, quality);
      return estimate with { IfOffsetHz = estimate.IfOffsetHz + center,
        WindowSeconds = channel.Length / rate };
    }
  }
}
