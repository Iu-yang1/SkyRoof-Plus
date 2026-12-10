using SkyRoof;
using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Foundation.Digital;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class LocalQ65AutoSessionTests
{
    private static Q65Decode Row(string text, float snr = -40) => new(text, 1500, 2.5f, snr, 0, 0);

    [Fact]
    public async Task DirectedExchangeDefersParityAndRejectsUnrelatedStations()
    {
        var sequence = Ft4QsoSequence.ForQ65("K1ABC", "FN42", "W1XYZ", 4);
        var sent = new List<string>();
        var expected = new List<long>();
        var replies = new Queue<Q65Decode[]>(new[]
        {
            new[] { Row("K1ABC W2XYZ -01", -1), Row("K1ABC W1XYZ -35") },
            new[] { Row("K1ABC W1XYZ RR73") }
        });
        long slot = 10;
        await LocalQ65AutoSession.RunAsync(sequence, 4,
            (message, minimum, _) => { sent.Add(message); expected.Add(minimum); long current = slot; slot += 4; return Task.FromResult(current); },
            (_, _) => Task.FromResult<Q65Decode[]?>(replies.Dequeue()),
            _ => { }, CancellationToken.None);
        Assert.Equal(new[] { "W1XYZ K1ABC FN42", "W1XYZ K1ABC R-40", "W1XYZ K1ABC 73" }, sent);
        Assert.Equal(new long[] { 0, 12, 16 }, expected);
        Assert.Equal(Ft4Exchange.Complete, sequence.Stage);
    }

    [Fact]
    public async Task MissingWindowsAndCancellationNeverTransmitAgain()
    {
        var sequence = Ft4QsoSequence.ForQ65("K1ABC", "FN42", "W1XYZ", 2);
        int sent = 0;
        await Assert.ThrowsAsync<TimeoutException>(() => LocalQ65AutoSession.RunAsync(sequence, 2,
            (_, _, _) => { sent++; return Task.FromResult(10L); },
            (_, _) => Task.FromResult<Q65Decode[]?>(null), _ => { }, CancellationToken.None));
        Assert.Equal(1, sent);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LocalQ65AutoSession.RunAsync(sequence, 2,
            (_, _, _) => { sent++; return Task.FromResult(10L); },
            (_, _) => Task.FromResult<Q65Decode[]?>([]), _ => { }, stop.Token));
        Assert.Equal(1, sent);
    }
    [Fact]
    public async Task OperatorTakeoverDoesNotAdvanceAnotherAutomaticTransmission()
    {
        var sequence = Ft4QsoSequence.ForQ65("K1ABC", "FN42", "W1XYZ", 3);
        bool automatic = true;
        int sent = 0;
        await LocalQ65AutoSession.RunAsync(sequence, 3, new LocalQ65AutoSession.Transport(
            (_, _, _) => { sent++; automatic = false; return Task.FromResult(10L); },
            (_, _) => throw new InvalidOperationException("Manual takeover should not await another RX"),
            _ => { }), CancellationToken.None, new(ContinueAutomatic: () => automatic));
        Assert.Equal(1, sent);
        Assert.False(sequence.Finished);
    }
    [Fact]
    public async Task ReenabledSequenceStartsAtNextUnsubmittedSlot()
    {
        var sequence = Ft4QsoSequence.ForQ65("K1ABC", "FN42", "W1XYZ", 3);
        long minimum = -1;
        bool automatic = true;
        await LocalQ65AutoSession.RunAsync(sequence, 3, new LocalQ65AutoSession.Transport(
            (_, slot, _) => { minimum = slot; automatic = false; return Task.FromResult(slot); },
            (_, _) => throw new InvalidOperationException("No receive after takeover"), _ => { }),
            CancellationToken.None, new(42, () => automatic));
        Assert.Equal(42L, minimum);
    }
    [Theory]
    [InlineData("CQ W1XYZ FN42", "W1XYZ", "FN42", 0)]
    [InlineData("CQ DX W1XYZ FN42", "W1XYZ", "FN42", 0)]
    [InlineData("K1ABC W1XYZ FN42", "W1XYZ", "FN42", 1)]
    [InlineData("K1ABC W1XYZ -35", "W1XYZ", null, 2)]
    [InlineData("W2XYZ W1XYZ -20", "W1XYZ", null, 0)]
    [InlineData("K1ABC W1XYZ RR73", "W1XYZ", null, 4)]
    [InlineData("K1ABC W1XYZ RRR", "W1XYZ", null, 4)]
    [InlineData("K1ABC W1XYZ 73", "W1XYZ", null, 4)]
    public void SelectedDecodeUsesTransmittingStationAndOppositeParity(string text, string peer, string? grid, int next)
    {
        var selected = Assert.IsType<Q65DecodeSelection>(Q65DecodeSelection.From(Row(text), "K1ABC", 100));
        Assert.Equal(peer, selected.Peer);
        Assert.Equal(grid, selected.Grid);
        Assert.Equal(next, selected.NextMessage);
        Assert.True(selected.OddTransmit);
        Assert.Null(Q65DecodeSelection.From(Row("K1ABC <...> -35"), "K1ABC", 100));
    }

    [Fact]
    public void ExplicitlySelectedDirectedReportStartsAtRogerReportWithoutInventingEarlierTx()
    {
        var selection = Assert.IsType<Q65DecodeSelection>(Q65DecodeSelection.From(Row("K1ABC W1XYZ -35"), "K1ABC", 101));
        var sequence = Ft4QsoSequence.ForQ65("K1ABC", "FN42", "W1XYZ", 3, selection.InitialContact);
        Assert.Equal(Ft4Exchange.RogerReport, sequence.Stage);
        Assert.Equal("W1XYZ K1ABC R-40", sequence.Message);
        Assert.Equal(-35, sequence.ReportReceived);
        Assert.Null(sequence.ReportSent);
        var staleAck = Ft4QsoSequence.ForQ65("K1ABC", "FN42", "W1XYZ", 3, new("K1ABC", "W1XYZ", "RR73", -40));
        Assert.Equal(Ft4Exchange.Grid, staleAck.Stage);
    }
    [Theory]
    [InlineData("FT4")]
    [InlineData("FT8")]
    [InlineData("MSK144")]
    [InlineData("Q65")]
    public void ReservedAcknowledgmentsNeverBecomeGridOrSignalReport(string mode)
    {
        var sequence = mode switch
        {
            "FT8" => Ft4QsoSequence.ForFt8("K1ABC", "FN42", "W1XYZ", 3),
            "MSK144" => Ft4QsoSequence.ForMsk144("K1ABC", "FN42", "W1XYZ", 3),
            "Q65" => Ft4QsoSequence.ForQ65("K1ABC", "FN42", "W1XYZ", 3),
            _ => new Ft4QsoSequence("K1ABC", "FN42", "W1XYZ", 3)
        };
        sequence.Sent();
        foreach (string ack in new[] { "RR73", "RRR", "73" })
        {
            sequence.Observe([new("K1ABC", "W1XYZ", ack, -5)]);
            Assert.Equal(Ft4Exchange.Grid, sequence.Stage);
            Assert.Null(sequence.PeerGrid);
            Assert.False(Ft4QsoSequence.TryReport(ack, out _));
        }
        sequence.Observe([new("K1ABC", "W1XYZ", "FN31", -5)]);
        Assert.Equal(Ft4Exchange.Report, sequence.Stage);
        Assert.Equal("FN31", sequence.PeerGrid);
        sequence.Sent();
        sequence.Observe([new("K1ABC", "W1XYZ", "-05", -5)]);
        Assert.Equal(Ft4Exchange.RogerReport, sequence.Stage);
        sequence.Sent();
        sequence.Observe([new("K1ABC", "W1XYZ", "RR73", -5)]);
        Assert.Equal(Ft4Exchange.Final73, sequence.Stage);
        Assert.Equal("FN31", sequence.PeerGrid);
        Assert.Equal(-5, sequence.ReportReceived);
    }

    [Fact]
    public void AcknowledgmentCannotCompleteSeededSequenceBeforeSendingReport()
    {
        var sequence = Ft4QsoSequence.ForQ65("K1ABC", "FN42", "W1XYZ", 3,
            new("K1ABC", "W1XYZ", "-35", -40));
        sequence.Observe([new("K1ABC", "W1XYZ", "RR73", -5)]);
        Assert.Equal(Ft4Exchange.RogerReport, sequence.Stage);
        Assert.Null(sequence.ReportSent);
        sequence.Sent();
        sequence.Observe([new("K1ABC", "W1XYZ", "RR73", -5)]);
        Assert.Equal(Ft4Exchange.Final73, sequence.Stage);
        Assert.Null(sequence.PeerGrid);
    }
}
