using System;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class SstvRxRasterOptionsTests
{
    [Theory]
    [InlineData(0, 1500)]
    [InlineData(1, 2300)]
    [InlineData(2, 2044)]
    [InlineData(2, 1200)]
    public void AnalyticToneEstimatorTracksIndependentSine(int preset, int hz)
    {
        var detector = new SstvAfToneDiscriminator(new(preset));
        double sum = 0;
        for (int i = 0; i < 4800; i++)
        {
            double tone = detector.Process((float)(.6 * Math.Sin(2 * Math.PI * hz * i / 48000)));
            if (i >= 2400) sum += tone;
        }
        Assert.True(detector.HasTone);
        Assert.InRange(sum / 2400, hz - 3, hz + 3);
    }

    [Theory]
    [InlineData(false, 1500, 2300)]
    [InlineData(true, 2044, 2300)]
    public void TwoPointCalibrationPreservesEndpoints(bool narrow, int black, int white)
    {
        var options = new SstvRxRasterOptions(0, 20, -20);
        Assert.Equal(0, options.Level(black + 20, narrow));
        Assert.Equal(255, options.Level(white - 20, narrow));
        Assert.Equal(127.5, options.Level((black + white) / 2.0, narrow), 8);
    }
}
