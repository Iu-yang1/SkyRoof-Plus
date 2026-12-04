using System;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;
public sealed class AfcFt4IdentityTests
{
    private static readonly DateTime Epoch = new(2026,12,4,0,0,0,DateTimeKind.Utc);
    private static string Raw(int hz,string message) => $"000000 -05  0.0 {hz,4} +   " + message;
    [Fact]
    public void AssociatesOnlyUniqueDecodeNearSelectedLane()
    {
        var obs=new AfcObservation(AfcSignalMode.FT4,Epoch,9,400,2,.99,true,
            Ft4FrameUtc:Epoch,Ft4Axis:1);
        var match=AfcFt4IdentityCapture.Match(new[] {Raw(1500,"CQ K1ABC FN42"),Raw(1700,"CQ W1XYZ FN31")},obs,Epoch);
        Assert.Equal("CQ K1ABC FN42",match?.Message);
        Assert.Equal(9L,match?.Generation);
        Assert.Null(AfcFt4IdentityCapture.Match(new[] {Raw(1500,"CQ K1ABC FN42"),Raw(1505,"CQ W1XYZ FN31")},obs,Epoch));
        Assert.Null(AfcFt4IdentityCapture.Match(new[] {Raw(1600,"CQ K1ABC FN42")},obs,Epoch));
    }
}
