using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public class Ft4NativeSlotTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeSlotRetainsParityAndKeyLead(bool odd)
    {
        var now = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
        var start = Ft4Sender.NextNativeSlot(now, odd);
        Assert.Equal(odd, ((start.Ticks / TimeSpan.FromMilliseconds(7500).Ticks) & 1) != 0);
        Assert.True(start.AddMilliseconds(Ft4Sender.PttOnMargin) - now >= TimeSpan.FromSeconds(2.5));
    }
}
