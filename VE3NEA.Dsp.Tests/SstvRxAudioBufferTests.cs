using System;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class SstvRxAudioBufferTests
{
    [Fact]
    public void SnapshotStartsAtLatestPictureAndRetainsPreCorrectionAudio()
    {
        var buffer = new SstvRxAudioBuffer(12);
        buffer.Append([.1f, .2f, .3f, .4f]);
        var mode = Assert.Single(SstvTxModeProfile.All, p => p.Name == "Martin 1");
        buffer.Mark(new(2, mode, true));
        buffer.Append([.5f, .6f, .7f, .8f]);
        var snapshot = buffer.Snapshot();
        Assert.Equal(2, snapshot.FirstSample);
        Assert.Equal(6, snapshot.Pcm.Length);
        Assert.InRange(snapshot.Pcm[0] / 32767f, .299f, .301f);
        buffer.Append([0, 0, 0, 0, 0, 0, 0, 0]);
        Assert.Null(buffer.Snapshot().Anchor);
        buffer.Reset();
        Assert.Empty(buffer.Snapshot().Pcm);
    }
}
