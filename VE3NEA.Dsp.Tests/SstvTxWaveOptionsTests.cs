using System;
using System.IO;
using NAudio.Wave;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class SstvTxWaveOptionsTests
{
    [Theory]
    [InlineData(-1000)]
    [InlineData(1000)]
    public void TxClockCompensatesDurationAndLevel(int ppm)
    {
        using var stream = new MemoryStream();
        using var wave = new WaveFileWriter(stream, new WaveFormat(48000, 16, 1));
        using var osc = new SstvWaveExporter.WaveOscillator(wave, default, new(ppm, .5));
        osc.Tone(1900, 1000);
        osc.Flush();
        Assert.Equal((long)Math.Round(48000 * (1 + ppm / 1e6)) * 2, wave.Length);
        wave.Flush();
        byte[] bytes = stream.ToArray();
        Assert.InRange(Math.Abs(BitConverter.ToInt16(bytes, 1000)), 0, 12289);
    }
    [Theory]
    [InlineData("Martin 1", 1)]
    [InlineData("MP73-N", 2)]
    [InlineData("AVT 90", 1)]
    public void RenderedRowsExcludeHeaderAndIdentifierAndUseTransmitClock(string name, int rowsPerScan)
    {
        var mode = Assert.Single(SstvTxModeProfile.All, x => x.Name == name);
        var timing = SstvRasterTiming.For(mode);
        var options = new SstvTxWaveOptions(850);
        double header = SstvRasterTiming.HeaderMs(mode);
        double Seconds(double ms) => ms * options.ClockScale / 1000;
        Assert.Equal(0, SstvRasterTiming.RenderedRows(mode, Seconds(header - 1), options));
        Assert.Equal(0, SstvRasterTiming.RenderedRows(mode, Seconds(header + timing.LineMs * .5), options));
        Assert.Equal(rowsPerScan, SstvRasterTiming.RenderedRows(mode, Seconds(header + timing.LineMs * 1.1), options));
        Assert.Equal(mode.Height, SstvRasterTiming.RenderedRows(mode, Seconds(header + timing.LineMs * timing.Lines + 1000), options));
    }
}
