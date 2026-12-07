using System;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class SstvAutomaticSyncClassifierTests
{
    [Fact]
    public void FourPeriodicPulsesIdentifyUniqueModeAndRejectNoise()
    {
        var mode = Assert.Single(SstvTxModeProfile.All, m => m.Name == "Martin 1");
        var timing = SstvRasterTiming.For(mode);
        var classifier = new SstvAutomaticSyncClassifier();
        int period = (int)Math.Round(timing.LineMs * 48);
        int length = (int)Math.Round(timing.SyncMs * 48);
        Assert.Null(classifier.Observe(new(0, 20)));
        for (int i = 0; i < 3; i++)
            Assert.Null(classifier.Observe(new(2000 + i * period, length)));
        var match = classifier.Observe(new(2000 + 3 * period, length));
        Assert.True(match.HasValue);
        Assert.Equal(mode, match.GetValueOrDefault().Mode);
        classifier.Reset();
        Assert.Null(classifier.Observe(new(2000, length)));
    }

    // Independent headerless FM test vector: protocol intervals, not the SkyRoof encoder.
    [Theory]
    [InlineData("MP73-N", 570, 9)]
    [InlineData("MP110-N", 858, 9)]
    [InlineData("MP140-N", 1090, 9)]
    [InlineData("MC110-N", 437.5, 8)]
    [InlineData("MC140-N", 548.5, 8)]
    [InlineData("MC180-N", 704.5, 8)]
    public void NarrowModesAcquireWithoutVis(string name, double periodMs, int syncMs)
    {
        var classifier = new SstvAutomaticSyncClassifier();
        int period = (int)Math.Round(periodMs * 48);
        int sync = syncMs * 48;
        int leading = 4800;
        var pcm = new float[leading + 5 * period];
        double phase = 0;
        for (int i = leading; i < pcm.Length; i++)
        {
            int at = (i - leading) % period;
            phase += 2 * Math.PI * (at < sync ? 1900 : 2044) / 48000;
            pcm[i] = (float)(.7 * Math.Sin(phase));
        }
        SstvSyncModeMatch? result = null;
        for (int i = 0; i < pcm.Length && result == null; i += 173)
            result = classifier.Push(pcm.AsSpan(i, Math.Min(173, pcm.Length - i)), i);
        Assert.True(result.HasValue, name);
        Assert.Equal(name, result.GetValueOrDefault().Mode.Name);
        Assert.InRange(result.GetValueOrDefault().StartSample, leading + 3 * period - 100,
            leading + 3 * period + 100);
    }

    [Fact]
    public void SilenceBetweenNarrowVideoTonesIsNotSync()
    {
        var classifier = new SstvAutomaticSyncClassifier();
        const int period = 27360;
        var pcm = new float[5 * period];
        double phase = 0;
        for (int i = 0; i < pcm.Length; i++)
        {
            phase += 2 * Math.PI * 2044 / 48000;
            if (i % period >= 432) pcm[i] = (float)(.7 * Math.Sin(phase));
        }
        for (int i = 0; i < pcm.Length; i += 173)
            Assert.Null(classifier.Push(pcm.AsSpan(i, Math.Min(173, pcm.Length - i)), i));
    }

    [Fact]
    public void InvalidIntervalsNeverIdentifyAFrame()
    {
        var classifier = new SstvAutomaticSyncClassifier();
        foreach (long start in new long[] { 1000, 2100, 8000, 8400, 12000, 36000 })
            Assert.Null(classifier.Observe(new(start, 240)));
    }
}
