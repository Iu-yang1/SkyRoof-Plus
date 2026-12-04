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
