using System;
using System.Linq;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class SstvManualSyncAcquisitionTests
{
    [Theory]
    [InlineData("Robot 36")]
    [InlineData("Robot 72")]
    [InlineData("PD120")]
    [InlineData("Martin 1")]
    [InlineData("Scottie 1")]
    [InlineData("MP73-N")]
    [InlineData("MC110-N")]
    public void ManualAcquisitionUsesTwoSyncPulsesWithoutVis(string name)
    {
        var profile = SstvTxModeProfile.All.FirstOrDefault(x => x.Name.Replace(" ", "") == name.Replace(" ", ""))
            ?? throw new InvalidOperationException("Missing mode " + name);
        var timing = SstvRasterTiming.For(profile);
        var detector = new SstvManualSyncAcquisition(timing);
        int period = (int)Math.Round(timing.LineMs * 48);
        int syncAt = (int)Math.Round(timing.SyncAtMs * 48);
        int syncSamples = (int)Math.Round(timing.SyncMs * 48);
        int leading = 4800;
        int length = leading + 3 * period;
        var pcm = new float[length];
        double phase = 0;
        for (int i = 0; i < pcm.Length; i++)
        {
            int within = (i - leading + period) % period;
            bool sync = i >= leading && within >= syncAt && within < syncAt + syncSamples;
            phase += 2 * Math.PI * (sync ? timing.SyncHz : 2100) / 48000;
            pcm[i] = (float)(.8 * Math.Sin(phase));
        }
        long? result = null;
        for (int i = 0; i < pcm.Length && !result.HasValue; i += 173)
            result = detector.Push(pcm.AsSpan(i, Math.Min(173, pcm.Length - i)));
        Assert.True(result.HasValue, name);
        Assert.InRange(result.GetValueOrDefault(), leading + period - 100, leading + period + 100);
    }
}
