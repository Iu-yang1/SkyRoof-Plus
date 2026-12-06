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
}
