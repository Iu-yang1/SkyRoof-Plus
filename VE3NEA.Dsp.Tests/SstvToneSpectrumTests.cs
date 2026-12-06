using System;
using System.Linq;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests
{
  public sealed class SstvToneSpectrumTests
  {
    [Theory]
    [InlineData(650)]
    [InlineData(1200)]
    [InlineData(1500)]
    [InlineData(1750)]
    [InlineData(1900)]
    [InlineData(2300)]
    [InlineData(2800)]
    public void TuningSpectrumLabelsCorrectAfFrequency(int hz)
    {
      const int rate = 48000;
      var audio = new float[4096];
      for (int i = 0; i < audio.Length; i++)
        audio[i] = (float)(0.75 * Math.Sin(2 * Math.PI * hz * i / rate));
      float[] spectrum = SstvToneSpectrum.Measure(audio);
      Assert.Equal(SstvToneSpectrum.BinCount, spectrum.Length);
      int strongest = Array.IndexOf(spectrum, spectrum.Max());
      int strongestHz = SstvToneSpectrum.MinHz +
        SstvToneSpectrum.BinStepHz * strongest;
      Assert.InRange(strongestHz, hz - 25, hz + 25);
      Assert.True(spectrum[strongest] > 0.2f);
    }

    [Theory]
    [InlineData(1750, 1500, -250)]
    [InlineData(1500, 1750, 250)]
    [InlineData(1450, 1200, -250)]
    [InlineData(1700, 1900, 200)]
    public void DragUsesTheSameAxisAsMeasuredBins(int observed, int target, int expected)
    {
      const int width = 480;
      int from = (int)Math.Round(SstvToneSpectrum.FrequencyFraction(observed) * width);
      int to = (int)Math.Round(SstvToneSpectrum.FrequencyFraction(target) * width);
      Assert.Equal(expected, SstvToneSpectrum.DragCorrectionHz(to - from, width));
    }

    [Fact]
    public void SilenceAndInvalidPcmNeverPaintAFalseSstvTone()
    {
      Assert.All(SstvToneSpectrum.Measure(new float[2048]),
        level => Assert.Equal(0, level));
      var invalid = new float[2048];
      invalid[32] = float.NaN;
      Assert.All(SstvToneSpectrum.Measure(invalid),
        level => Assert.Equal(0, level));
    }
  }
}
