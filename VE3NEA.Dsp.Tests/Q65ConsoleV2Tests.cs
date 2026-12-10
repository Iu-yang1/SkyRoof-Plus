using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class Q65ConsoleV2Tests
{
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
}
