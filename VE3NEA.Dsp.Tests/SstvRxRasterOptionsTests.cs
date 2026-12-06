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
    [InlineData(1500, -250)]
    [InlineData(1900, 250)]
    [InlineData(2044, -100)]
    [InlineData(2300, 100)]
    public void NoiseAndSlowFadingPreserveMeanTone(int nominal, int offset)
    {
        var detector = new SstvAfToneDiscriminator(new(2));
        var random = new Random(731);
        double measured = 0;
        int valid = 0;
        double hz = nominal + offset;
        for (int i = 0; i < 48000; i++)
        {
            double amplitude = .45 + .25 * Math.Cos(2 * Math.PI * i / 12000);
            double gaussian = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) *
                Math.Cos(2 * Math.PI * random.NextDouble());
            double tone = detector.Process((float)(amplitude * Math.Sin(2 * Math.PI * hz * i / 48000) + .04 * gaussian));
            if (i >= 2400 && detector.HasTone) { measured += tone; valid++; }
        }
        Assert.True(valid > 44000);
        Assert.InRange(measured / valid, hz - 8, hz + 8);
    }

    [Theory]
    [InlineData(1250)]
    [InlineData(1650)]
    [InlineData(2050)]
    [InlineData(2550)]
    public void VideoImageRejectionReducesSteadyStateFrequencyRipple(int hz)
    {
        var sync = new SstvAfToneDiscriminator();
        var video = new SstvAfToneDiscriminator(video: true);
        double syncPower = 0, videoPower = 0;
        for (int n = 0; n < 4800; n++)
        {
            float sample = (float)(.7 * Math.Sin(2 * Math.PI * hz * n / 48000));
            double a = sync.Process(sample) - hz;
            double b = video.Process(sample) - hz;
            if (n < 2400) continue;
            syncPower += a * a;
            videoPower += b * b;
        }
        Assert.True(videoPower < syncPower * .25,
            $"Tone {hz}: sync squared error {syncPower:F1}; video {videoPower:F1}");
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
