using SkyRoof;
using SkyRoof.Orbit.Contracts;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class EchoCalibrationTests
{
    [Theory]
    [InlineData(true, 1, 1840, 1840)]
    [InlineData(false, 1, 1840, -1840)]
    [InlineData(true, -1, 1840, -1840)]
    [InlineData(false, -1, -1840, -1840)]
    public void SignedCorrection(bool invert, int axis, int residual, int expected)
    {
        Assert.True(EchoCalibrationMath.TryUpdate(0, residual,
            EchoCalibrationMath.Response(invert, axis, 0, true), out long next));
        Assert.Equal((long)expected, next);
    }

    [Fact]
    public void CalibrationSurvivesChangingPassbandPosition()
    {
        var band = new SatellitePassband(435610000,435640000,145930000,145960000,true);
        Assert.Equal(145958160, band.UplinkNominal(-1840, 0));
        Assert.Equal(145939160, band.UplinkNominal(-1840, 19000));
        Assert.False(EchoCalibrationMath.TryUpdate(-1840,4,-1,out long unchanged));
        Assert.Equal(-1840, unchanged);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, -1)]
    [InlineData(false, 1)]
    [InlineData(false, -1)]
    public void OneShotConvergesThroughoutLeoRangeRates(bool invert, int axis)
    {
        foreach (double factor in new[] { -0.000027, -0.00001, 0, 0.00001, 0.000027 })
        foreach (bool doppler in new[] { false, true })
        foreach (long initial in new long[] { -2000, -1840, 0, 1840, 2000 })
        {
            const long actual = -1375;
            double response = EchoCalibrationMath.Response(invert, axis, factor, doppler);
            double residual = (initial - actual) * response;
            Assert.True(EchoCalibrationMath.TryUpdate(initial, residual, response, out long next));
            Assert.Equal(actual, next);
            Assert.False(EchoCalibrationMath.TryUpdate(next, 0, response, out _));
        }
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    [InlineData(false, -1)]
    public void FrozenCwTxDoesNotBecomePermanentCalibration(bool invert, int axis)
    {
        const double factor = 0.00002, rfError = 175;
        double response = EchoCalibrationMath.Response(invert, axis, factor, true);
        double measured = 45 * response + Math.CopySign(
            (1 - factor) * (1 - factor), response) * rfError;
        double residual = EchoCalibrationMath.RemoveFixedTxError(measured, rfError, response, factor);
        Assert.True(EchoCalibrationMath.TryUpdate(0, residual, response, out long next));
        Assert.Equal(-45, next);
    }

    [Theory]
    [InlineData(true, 1, -1)]
    [InlineData(true, -1, 1)]
    [InlineData(false, 1, 1)]
    [InlineData(false, -1, -1)]
    public void Ft4XitRespectsBothSidebands(bool invert, int rxAxis, int txAxis)
    {
        Assert.Equal(2500d, EchoCalibrationMath.ExpectedFt4Audio(invert, rxAxis, txAxis, 1500, txAxis * 1000));
        Assert.Equal(1500d, EchoCalibrationMath.ExpectedFt4Audio(invert, rxAxis, txAxis, 1500, 0));
    }

    [Fact]
    public void NativeFt4MessageExcludesDecoderAnnotations()
    {
        string raw = new string(' ', 24) + "CQ BG5JSU OL79".PadRight(35) + " a7";
        Assert.Equal("CQ BG5JSU OL79", EchoCalibrationMath.NativeFt4Message(raw));
    }

    [Fact]
    public void ExplicitGroupsShareAndClearWithoutAffectingOtherTransmitters()
    {
        var settings = new SatelliteSettings();
        var a = new TransmitterCustomization { uuid = "a", CalibrationGroupId = "sat:linear" };
        var b = new TransmitterCustomization { uuid = "b", CalibrationGroupId = "sat:linear" };
        var c = new TransmitterCustomization { uuid = "c" };
        settings.TransmitterCustomizations.Add("a", a);
        settings.TransmitterCustomizations.Add("b", b);
        settings.TransmitterCustomizations.Add("c", c);
        settings.SaveEchoCalibration(a,-1840,DateTime.UtcNow);
        Assert.Equal(-1840,b.EchoCalibrationHz);
        Assert.Equal(0,c.EchoCalibrationHz);
        settings.SaveEchoCalibration(b,0,DateTime.UtcNow);
        Assert.Equal(0,a.EchoCalibrationHz);
    }
}
