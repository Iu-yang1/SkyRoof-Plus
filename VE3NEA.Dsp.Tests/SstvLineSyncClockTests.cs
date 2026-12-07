using System;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class SstvLineSyncClockTests
{
    [Theory]
    [InlineData(-600)]
    [InlineData(250)]
    [InlineData(1000)]
    public void LeastSquaresMeasuresClockSeparatelyFromPhase(int ppm)
    {
        const double period = 21429.408;
        var clock = new SstvLineSyncClock(period);
        for (int line = 0; line < 80; line++)
        {
            double position = 65 + line * period * (1 + ppm / 1e6) + 2 * Math.Sin(line);
            Assert.True(clock.Observe(line, position));
        }
        Assert.True(clock.Snapshot.Locked);
        Assert.InRange(clock.Snapshot.ClockPpm, ppm - 2, ppm + 2);
        Assert.InRange(clock.Snapshot.PhaseSamples, 63, 67);
        Assert.False(clock.Observe(80, clock.Predict(80) + 1000));
        Assert.Equal(80, clock.Snapshot.Observations);
    }

    [Fact]
    public void PulseMeasurementSeparatesFrequencyFromTiming()
    {
        var timing = new SstvRasterTiming(150, 240, 0, 9, 1200);
        float[] tones = new float[7200];
        Array.Fill(tones, 1900);
        for (int i = 40; i < 40 + 432; i++)
            tones[i] = (float)(1235 + 100 * Math.Sin(i * 2 * Math.PI / 13.0));
        var measured = SstvLineSyncMeasurement.Measure(tones, timing);
        Assert.True(measured.HasValue);
        Assert.InRange(measured.GetValueOrDefault().FrequencyErrorHz, 20, 50);
        Assert.InRange(measured.GetValueOrDefault().PhaseSamples, 0, 80);
    }
}
