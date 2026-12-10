using System.Runtime.InteropServices;
using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class IcomNativeWaveformTests
{
    [Fact]
    public async Task DigitalSamplesAdvanceOnlyAfterSubmission()
    {
        short[] samples = Enumerable.Repeat((short)8192, 1000).ToArray();
        using var wave = new IcomNativeWaveform(MemoryMarshal.AsBytes(samples.AsSpan()).ToArray(), 48000);
        Assert.All(wave.NextFrame(), x => Assert.Equal(0f, x));
        wave.Start();
        Assert.All(wave.NextFrame(), x => Assert.Equal(0.25f, x));
        Assert.Equal(0, wave.PositionSeconds);
        wave.ConfirmFrame();
        Assert.Equal(0.02, wave.PositionSeconds, 6);
        var tail = wave.NextFrame();
        Assert.All(tail.Take(40), x => Assert.Equal(0.25f, x));
        Assert.All(tail.Skip(40), x => Assert.Equal(0f, x));
        Assert.False(wave.Completion.IsCompleted);
        wave.ConfirmFrame();
        Assert.Null(await wave.Completion);
    }

    [Fact]
    public async Task PttLossDoesNotCompleteAsSuccessful()
    {
        using var wave = new IcomNativeWaveform(new byte[1920], 48000);
        wave.PttLost();
        Assert.False(wave.Completion.IsCompleted);
        wave.Start();
        wave.PttLost();
        Assert.IsType<IOException>(await wave.Completion);
    }

    [Theory]
    [InlineData(8000)]
    [InlineData(11025)]
    [InlineData(48000)]
    public async Task NegotiatedRatePreservesDuration(int rate)
    {
        using var wave = new IcomNativeWaveform(new byte[96000], rate);
        wave.Start();
        for (int i = 0; i < 50; i++)
        {
            wave.NextFrame();
            wave.ConfirmFrame();
        }
        Assert.Null(await wave.Completion);
        Assert.Equal(1, wave.PositionSeconds, 6);
    }
}
