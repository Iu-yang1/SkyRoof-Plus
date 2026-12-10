using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using SkyRoof;
using SkyRoof.Remote.Dsp;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class Q65ConsoleV2Tests
{
    [Fact]
    public void ConsoleDecodeRowGrowsInsteadOfOperatingDeck()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var host = new Panel { Size = new Size(1060, 620) };
                var root = Q65ConsolePanel.CreateConsoleLayout();
                for (int i = 0; i < 5; i++)
                    root.Controls.Add(new Panel { Dock = DockStyle.Fill, Height = 30 }, 0, i);
                host.Controls.Add(root);
                host.CreateControl();
                host.PerformLayout();
                root.PerformLayout();
                int[] before = root.GetRowHeights();
                host.Height += 480;
                host.PerformLayout();
                root.PerformLayout();
                int[] after = root.GetRowHeights();
                Assert.Equal(270, before[3]);
                Assert.Equal(66, before[4]);
                Assert.Equal(before[3], after[3]);
                Assert.Equal(before[4], after[4]);
                Assert.Equal(480, after[1] - before[1]);
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    [Fact]
    public void DisplayPrefersSingleAndRetainsAverageOnlyAndSeparateSignals()
    {
        var single = new Q65Decode("CQ K1ABC FN42", 1500, 0, -24, 0, 0);
        var duplicate = single with { Averaged = true, FrequencyHz = 1502, SnrDb = -20 };
        var weak = new Q65Decode("CQ W1XYZ FN31", 1510, 0, -29, 0, 0) with { Averaged = true };
        var separate = single with { FrequencyHz = 1530, Averaged = true };
        var rows = Q65ConsolePanel.DistinctDisplayRows([duplicate, weak, separate, single]);
        Assert.Equal(3, rows.Length);
        Assert.Contains(single, rows);
        Assert.Contains(weak, rows);
        Assert.Contains(separate, rows);
        Assert.DoesNotContain(duplicate, rows);
        Assert.True(Q65ConsolePanel.InRxFrequencyWindow(1400, 1500, 100));
        Assert.True(Q65ConsolePanel.InRxFrequencyWindow(1600, 1500, 100));
        Assert.False(Q65ConsolePanel.InRxFrequencyWindow(1601, 1500, 100));
    }

    [Fact]
    public void Q65AdifUsesStandardFieldsAndDoesNotInventSatellite()
    {
        var qso = new QsoInfo { Mode = "MFSK", Submode = "Q65", Q65Mode = "60B", PropagationMode = "EME",
            FrequencyHz = 432080000, Utc = new DateTime(2026, 12, 10, 23, 59, 0, DateTimeKind.Utc),
            EndUtc = new DateTime(2026, 12, 11, 0, 1, 0, DateTimeKind.Utc), Band = "70cm" };
        var fields = qso.ToAdifEntry();
        Assert.Equal("Q65", fields["SUBMODE"]); Assert.Equal("EME", fields["PROP_MODE"]);
        Assert.Equal("432.08", fields["FREQ"]); Assert.Equal("20261211", fields["QSO_DATE_OFF"]);
        Assert.Equal("000100", fields["TIME_OFF"]); Assert.Equal("60B", fields["APP_SKYROOF_Q65_SUBMODE"]);
        Assert.False(fields.ContainsKey("SAT_NAME"));
        Assert.Equal("FT4", new QsoInfo { Mode = "MFSK" }.ToAdifEntry()["SUBMODE"]);
    }

    [Theory]
    [InlineData(144120000, "2m")]
    [InlineData(432080000, "70cm")]
    [InlineData(1296065000, "23cm")]
    [InlineData(50275000, "6m")]
    public void FrequencyBandUsesRfRatherThanCatIf(long hz, string band) => Assert.Equal(band, Q65LogBand.FromHz(hz));

    [Fact]
    public void TuneToneHasRequestedFrequencyAndLevel()
    {
        var samples = LocalQ65Transmit.TunePcm(1500, .25f, 1);
        Assert.Equal(48000, samples.Length);
        Assert.InRange(samples.Max(x => (int)x), 8190, 8193);
        Assert.Equal(samples[8], samples[40]);
    }

    [Fact]
    public void ManualTakeoverPreservesAuthorizationWhenMonitorStops()
    {
        var session = new Q65ConsoleSession();
        var tx = session.BeginTransmission(true);
        try
        {
            session.TakeManualControl();
            session.StopReceive();
            Assert.False(tx.IsCancellationRequested);
            Assert.True(session.State.TransmissionActive);
            Assert.False(session.State.AutomaticExchangeActive);
        }
        finally { session.EndTransmission(tx); }
    }

    [Fact]
    public void SpectrumPeakAndZoomAreBasedOnPhysicalFrequency()
    {
        var pcm = Enumerable.Range(0, 32768).Select(n => (float)Math.Sin(2 * Math.PI * 1500 * n / 48000)).ToArray();
        var levels = Q65AfSpectrum.Measure(pcm);
        int peak = Array.IndexOf(levels, levels.Max());
        Assert.InRange(peak * 48000.0 / 32768, 1498, 1502);
        Assert.InRange(Q65Waterfall.Span(1000, 1, 0), 1464, 1465);
        Assert.Equal(500.0, Q65Waterfall.Span(1000, 16, 3500));
    }
    [Fact]
    public void AverageParityGapAndClearEpochResetIndependently()
    {
        var even = new Q65AverageSequence();
        var odd = new Q65AverageSequence();
        Assert.Equal((true, 1), even.Next(100, 0));
        Assert.Equal((true, 1), odd.Next(101, 0));
        Assert.Equal((false, 2), even.Next(102, 0));
        Assert.Equal((false, 2), odd.Next(103, 0));
        Assert.Equal((true, 1), even.Next(106, 0));
        Assert.Equal((false, 3), odd.Next(105, 0));
        Assert.Equal((true, 1), even.Next(108, 1));
        Assert.Equal((true, 1), odd.Next(107, 1));
        Assert.Equal((false, 2), even.Next(110, 1));
    }

    [Theory]
    [InlineData(15)]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(300)]
    public void TimingSelectsFutureRequestedParityAndMinimumSlot(int seconds)
    {
        const long now = 1_800_000_000_000_000_000L;
        long minimum = now / (seconds * 1_000_000_000L) + 1;
        foreach (bool odd in new[] { false, true })
        {
            long slot = SkyRoof.Remote.Foundation.Digital.Q65SlotTiming.Select(now, seconds, 6000, 100, odd, minimum);
            Assert.True(slot >= minimum);
            Assert.Equal(odd, (slot & 1) != 0);
            Assert.True(SkyRoof.Remote.Foundation.Digital.Q65SlotTiming.Target(slot, seconds, 6000, 100) >= now + 3_000_000_000L);
        }
    }
}
