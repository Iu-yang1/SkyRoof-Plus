using System;
using System.IO;
using NAudio.Wave;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class SstvTuneWaveExporterTests
{
    [Theory]
    [InlineData(1500)]
    [InlineData(1750)]
    [InlineData(2300)]
    public void TuneExportsSelectedFrequencyAndDuration(int hz)
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            SstvTuneWaveExporter.Export(path, hz, 1);
            using var reader = new WaveFileReader(path);
            Assert.Equal(96000, reader.Length);
            byte[] bytes = new byte[4800];
            reader.Position = 20000;
            reader.ReadExactly(bytes);
            int crossings = 0;
            for (int i = 2; i < bytes.Length; i += 2)
                if (BitConverter.ToInt16(bytes, i - 2) <= 0 && BitConverter.ToInt16(bytes, i) > 0) crossings++;
            Assert.InRange(crossings * 20, hz - 20, hz + 20);
        }
        finally { File.Delete(path); }
    }
}
