using SkyRoof;
using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Ipc;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class LocalQ65ReceiveTests
{
    [Fact]
    public async Task SlowSpectrumConsumerDoesNotLoseCompleteNativePcmSlot()
    {
        var geometry = Q65Codec.Geometry("15A");
        var pcm = new float[15 * 48000];
        var encoded = Q65Codec.Encode(geometry, "CQ K1ABC FN42", 1500, .5f, 48000);
        int offset = geometry.TxStartSamples12k * 4;
        foreach (short sample in encoded) pcm[offset++] = sample / 32768f;
        var captured = new TaskCompletionSource<(long Slot, Q65Decode[] Rows)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        using var receiver = new LocalQ65Receive(geometry,
            new Q65RxConfiguration { RxHz = 1500, ToleranceHz = 100, ApMode = 0 },
            (slot, rows) => captured.TrySetResult((slot, rows)),
            status => { if (status.Key == "RxError") captured.TrySetException(new InvalidDataException(status.Format())); },
            _ => release.Wait(TimeSpan.FromSeconds(25)));
        try
        {
            var start = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
            receiver.PushPcm(pcm, start.AddSeconds(15));
            var result = await captured.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(new DateTimeOffset(start).ToUnixTimeSeconds() / 15, result.Slot);
            Assert.Contains(result.Rows, row => row.Text.Trim() == "CQ K1ABC FN42");
            Assert.Equal(1L, receiver.CapturedSlots);
            Assert.Equal(0L, receiver.DroppedSlots);
            Assert.True(receiver.DroppedSpectrumFrames > 0);
        }
        finally { release.Set(); }
    }

    [Fact]
    public void ClearAverageRejectsInFlightOldAverageButKeepsSingleDecode()
    {
        var geometry = Q65Codec.Geometry("15A");
        using var receiver = new LocalQ65Receive(geometry, new Q65RxConfiguration { Averaging = true },
            (_, _) => { }, _ => { }, _ => { });
        var single = new Q65Decode("CQ K1ABC FN42", 1500, 0, -20, 0, 0);
        var averaged = single with { Averaged = true, AverageEpoch = receiver.AverageEpoch };
        Assert.Equal(2, receiver.CurrentRows([single, averaged]).Length);
        receiver.ClearAverage();
        Assert.Equal(single, Assert.Single(receiver.CurrentRows([single, averaged])));
        receiver.UpdateConfiguration(new Q65RxConfiguration { Averaging = true, HisCall = "W1XYZ" });
        Assert.True(receiver.AverageEpoch > averaged.AverageEpoch);
    }
}
