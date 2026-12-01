using Google.Protobuf;
using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class RemoteSstvAfInputTests
{
    private static StationSignalFrame Frame(ulong epoch, ulong index, int channels, byte[] bytes) =>
        new() { Epoch = epoch, FirstSampleIndex = index, SampleRate = 48000, Channels = channels,
            SampleCount = bytes.Length / (2 * channels), Payload = ByteString.CopyFrom(bytes) };

    [Fact]
    public void StereoAndContinuityResetAreDerivedFromActualPcm()
    {
        var input = new RemoteSstvAfInput();
        var first = input.Decode(Frame(1, 10, 2, [0, 64, 0, 64]));
        Assert.True(first.Reset);
        Assert.Equal(0.5f, Assert.Single(first.Audio));
        Assert.False(input.Decode(Frame(1, 11, 2, [0, 0, 0, 0])).Reset);
        Assert.True(input.Decode(Frame(1, 13, 2, [0, 0, 0, 0])).Reset);
        Assert.True(input.Decode(Frame(2, 14, 2, [0, 0, 0, 0])).Reset);
        Assert.True(input.Decode(Frame(2, 15, 1, [0, 128])).Reset);
        var malformed = Frame(2, 16, 1, [0, 0]);
        malformed.SampleRate = 44100;
        Assert.Throws<InvalidDataException>(() => input.Decode(malformed));
    }
}
