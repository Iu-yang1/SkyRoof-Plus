using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public class Ft4NativeSlotTests
{
    [Fact]
    public async Task PendingNativeSlotCanBeCancelledWithoutBlocking()
    {
        using var stop = new CancellationTokenSource();
        var wait = Ft4Sender.WaitUntilAsync(DateTime.UtcNow.AddMinutes(1), stop.Token);
        Assert.False(wait.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }

    [Theory]
    [InlineData(100L, false, true)]
    [InlineData(100L, true, false)]
    [InlineData(101L, true, true)]
    [InlineData(101L, false, false)]
    public void NativeSlotCannotKeyAfterParityChanges(long slot, bool odd, bool expected) =>
        Assert.Equal(expected, Ft4Sender.MatchesNativeSlot(slot, odd));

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
