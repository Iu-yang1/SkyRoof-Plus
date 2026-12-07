using System;

namespace SkyRoof.SSTV
{
  /// <summary>
  /// Lightweight, bounded 48-kHz AF spectrum for the MMSSTV-style receive
  /// tuning strip. No hardware/CAT writes and no native FFT dependencies.
  /// </summary>
  public static class SstvToneSpectrum
  {
    public const int MinHz = 600;
    public const int MaxHz = 3000;
    public const int BinStepHz = 25;
    public const int BinCount = (MaxHz - MinHz) / BinStepHz + 1;
    public static double FrequencyFraction(double frequencyHz) =>
      (frequencyHz - MinHz) / (MaxHz - MinHz);

    public static int DragCorrectionHz(int deltaPixels, int spectrumWidth) =>
      spectrumWidth > 0 ? (int)Math.Round(deltaPixels * (MaxHz - MinHz) / (double)spectrumWidth) : 0;

    private const int SampleRate = 48000;
    private const int WindowSamples = 2048;
    private static readonly double[] Hann = CreateHann();
    private static readonly double[] Coefficients = CreateCoefficients();

    private static double[] CreateHann()
    {
      var window = new double[WindowSamples];
      for (int i = 0; i < window.Length; i++)
        window[i] = .5 - .5 * Math.Cos(2 * Math.PI * i / (WindowSamples - 1));
      return window;
    }

    private static double[] CreateCoefficients()
    {
      var result = new double[BinCount];
      for (int i = 0; i < result.Length; i++)
        result[i] = 2 * Math.Cos(2 * Math.PI *
          (MinHz + i * BinStepHz) / SampleRate);
      return result;
    }

    public static float[] Measure(ReadOnlySpan<float> samples)
    {
      var levels = new float[BinCount];
      if (samples.Length < WindowSamples) return levels;
      ReadOnlySpan<float> audio = samples.Slice(samples.Length - WindowSamples);
      for (int b = 0; b < levels.Length; b++)
      {
        double coeff = Coefficients[b];
        double prev = 0, prev2 = 0;
        for (int n = 0; n < WindowSamples; n++)
        {
          if (!float.IsFinite(audio[n])) return new float[BinCount];
          double value = audio[n] * Hann[n] + coeff * prev - prev2;
          prev2 = prev;
          prev = value;
        }
        double power = Math.Max(0, prev2 * prev2 + prev * prev - coeff * prev * prev2);
        // Scale to 0..1 relative to a full-scale sine with Hann window.
        double amplitude = 4.0 * Math.Sqrt(power) / WindowSamples;
        levels[b] = (float)Math.Clamp(amplitude, 0, 1);
      }
      return levels;
    }
  }
}
