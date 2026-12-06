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

    [Fact]
    public void InvalidIntervalsNeverIdentifyAFrame()
    {
        var classifier = new SstvAutomaticSyncClassifier();
        foreach (long start in new long[] { 1000, 2100, 8000, 8400, 12000, 36000 })
            Assert.Null(classifier.Observe(new(start, 240)));
    }
}
