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
    [Theory]
    [InlineData(144120000)]
    [InlineData(432080000)]
    [InlineData(1296065000)]
    public void EachModePreservesItsFrequencyReference(double dial)
    {
        const double af = 1500;
        var self = new EmePathPrediction(1.000002, 1.000003, 2.5, 2.6)
        { LocalReceiveRatio = 1.000001, LocalTransmitRatio = 1.0000015 };
        var dx = new EmePathPrediction(0.999999, 0.999998, 2.6, 2.7);
        const double peerEcho = 0.999996;
        double tone = dial + af;
        double Rx(Q65DopplerMode mode) => Q65Astronomy.ReceiveDial(mode, dial, af, self, dx) + af;
        double Tx(Q65DopplerMode mode) => Q65Astronomy.TransmitDial(mode, dial, af, self, dx, peerEcho) + af;
        Assert.Equal(tone, Tx(Q65DopplerMode.OwnEcho));
        Assert.Equal(tone * self.ReceiveRatio, Rx(Q65DopplerMode.OwnEcho), 5);
        Assert.Equal(tone, Tx(Q65DopplerMode.FullToDx) * dx.TransmitRatio, 5);
        Assert.Equal(tone * dx.ReceiveRatio, Rx(Q65DopplerMode.FullToDx), 5);
        Assert.Equal(tone, Tx(Q65DopplerMode.ConstantOnMoon) * self.LocalTransmitRatio!.Value, 5);
        Assert.Equal(tone * self.LocalReceiveRatio!.Value, Rx(Q65DopplerMode.ConstantOnMoon), 5);
        Assert.Equal(tone * peerEcho, Tx(Q65DopplerMode.OnDxEcho) * dx.TransmitRatio, 5);
        Assert.Equal(tone * dx.ReceiveRatio, Rx(Q65DopplerMode.OnDxEcho), 5);
        Assert.Equal(tone, Rx(Q65DopplerMode.CallDx));
        Assert.Equal(tone, Tx(Q65DopplerMode.CallDx) * self.TransmitRatio, 5);
        Assert.Equal(tone, Tx(Q65DopplerMode.RxOnly));
        Assert.Equal(tone * dx.ReceiveRatio, Rx(Q65DopplerMode.RxOnly), 5);
        Assert.Equal(tone, Rx(Q65DopplerMode.NominalCat));
        Assert.Equal(tone, Tx(Q65DopplerMode.None));
    }
}
