using SkyRoof;
using SkyRoof.Orbit.Contracts;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class LocalQ65DopplerTests
{
    [Theory]
    [InlineData(432080000)]
    [InlineData(1296065000)]
    public void DialCorrectionIncludesAudioAndUsesDistinctPathRatios(double dial)
    {
        const double af = 1500;
        var path = new EmePathPrediction(1.000001, 0.999998, 2.5, 2.6);
        double rx = Q65Astronomy.RxDial(dial, af, path);
        double tx = Q65Astronomy.TxDial(dial, af, path);
        Assert.Equal((dial + af) * path.ReceiveRatio, rx + af, 5);
        Assert.Equal(dial + af, (tx + af) * path.TransmitRatio, 5);
        Assert.True(tx > rx);
        var stationary = new EmePathPrediction(1, 1, 2.5, 2.5);
        Assert.Equal(dial, Q65Astronomy.RxDial(dial, af, stationary));
        Assert.Equal(dial, Q65Astronomy.TxDial(dial, af, stationary));
    }
}
