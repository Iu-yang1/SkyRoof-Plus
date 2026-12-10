using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class Q65ConsoleSessionTests
{
    [Fact]
    public void ManualTransmissionIsNotCancelledByStoppingReceive()
    {
        var session = new Q65ConsoleSession();
        Assert.Equal(new Q65ConsoleState(false, false, false), session.State);
        var tx = session.BeginTransmission(false);
        try
        {
            Assert.Equal(new Q65ConsoleState(false, true, false), session.State);
            session.StopReceive();
            Assert.False(tx.IsCancellationRequested);
            session.CancelTransmission();
            Assert.True(tx.IsCancellationRequested);
            Assert.True(session.State.TransmissionActive);
        }
        finally { session.EndTransmission(tx); }
        Assert.Equal(new Q65ConsoleState(false, false, false), session.State);
    }

    [Fact]
    public void AutomaticExchangeIsCancelledByStoppingReceive()
    {
        var session = new Q65ConsoleSession();
        var tx = session.BeginTransmission(true);
        try
        {
            Assert.Equal(new Q65ConsoleState(false, true, true), session.State);
            Assert.Throws<InvalidOperationException>(() => session.BeginTransmission(false));
            session.StopReceive();
            Assert.True(tx.IsCancellationRequested);
            Assert.True(session.State.AutomaticExchangeActive);
        }
        finally { session.EndTransmission(tx); }
        Assert.Equal(new Q65ConsoleState(false, false, false), session.State);
    }
}
