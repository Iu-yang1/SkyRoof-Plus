using System;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;
public sealed class AfcSampleClockTests
{
    private static readonly DateTime Epoch=new(2026,12,5,0,0,0,DateTimeKind.Utc);
    [Fact]
    public void DeviceQpcNotCallbackArrivalDefinesWindowEnd()
    {
        var clock=new AfcSampleClock(10000000,Epoch);
        var a=clock.Map(0,10000000,480,48000,false,false,Epoch.AddSeconds(1));
        var b=clock.Map(480,10100000,480,48000,false,false,Epoch.AddSeconds(2));
        Assert.Equal(Epoch.AddMilliseconds(10),a.EndUtc);
        Assert.Equal(Epoch.AddMilliseconds(20),b.EndUtc);
        Assert.True(b.HardwareTimestamp);Assert.False(b.Discontinuity);
        var gap=clock.Map(1440,10300000,480,48000,false,false,Epoch.AddSeconds(3));
        Assert.True(gap.Discontinuity);
        var bad=clock.Map(1920,0,480,48000,false,true,Epoch.AddSeconds(4));
        Assert.False(bad.HardwareTimestamp);Assert.True(bad.Discontinuity);
        Assert.Equal(gap.EndUtc.AddMilliseconds(10),bad.EndUtc);
    }
}
