using System;
using System.Drawing;
using System.IO;
using NAudio.Wave;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

// Independent full-frame PCM source, based on public M2/S2 timing tables:
// https://sstv.org.uk/docs/modes/detail/martin-m2/
// https://sstv.org.uk/docs/modes/detail/scottie-s2/
// No production encoder, VIS generator, timing catalogue or RGB converter is
// used to generate this fixture. Headerless replay isolates raster decoding.
public sealed class SstvPublishedTimingTests
{
    [Theory]
    [InlineData("Martin 2", false, 73.216, 250)]
    [InlineData("Scottie 2", true, 88.064, -250)]
    public void PublishedTimingReconstructsFullColorFrame(string name, bool scottie, double scan, double offset)
    {
        var mode = Assert.Single(SstvTxModeProfile.All, m => m.Name == name);
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            using (var wave = new WaveFileWriter(path, new WaveFormat(48000, 16, 1)))
            {
                var source = new ReferenceToneWriter(wave, offset);
                for (int row = 0; row < 256; row++)
                    WriteLine(source, scottie, scan, row < 128);
            }
            using var actual = SstvOfflineRasterDecoder.Decode(path, mode,
                pitchCorrectionHz: offset, options: new SstvRasterReplayOptions(true, 0));
            Assert.Equal(320, actual.Width);
            Assert.Equal(256, actual.Height);
            // Sample interior of each quadrant, away from transition edges.
            for (int y = 16; y < 256; y += 32)
            for (int x = 16; x < 320; x += 32)
            {
                var expected = Expected(y < 128, x < 160);
                Color pixel = actual.GetPixel(x, y);
                Assert.InRange(Math.Abs(pixel.R - expected.R), 0, 25);
                Assert.InRange(Math.Abs(pixel.G - expected.G), 0, 25);
                Assert.InRange(Math.Abs(pixel.B - expected.B), 0, 25);
            }
        }
        finally { File.Delete(path); }
    }

    private static Color Expected(bool top, bool left) =>
        top ? (left ? Color.Red : Color.Lime) : (left ? Color.Blue : Color.White);

    private static void WriteLine(ReferenceToneWriter source, bool scottie, double scan, bool top)
    {
        var left = Expected(top, true);
        var right = Expected(top, false);
        double porch = scottie ? 1.5 : .572;
        if (!scottie) source.Tone(4.862, 1200);
        source.Tone(porch, 1500);
        source.Channel(scan, left.G, right.G);
        source.Tone(porch, 1500);
        source.Channel(scan, left.B, right.B);
        if (scottie) source.Tone(9, 1200);
        source.Tone(porch, 1500);
        source.Channel(scan, left.R, right.R);
        if (!scottie) source.Tone(porch, 1500);
    }

    private sealed class ReferenceToneWriter(WaveFileWriter wave, double offset)
    {
        private double milliseconds, phase;
        private long samples;
        internal void Channel(double duration, int left, int right)
        {
            Tone(duration / 2, 1500 + 800.0 * left / 255);
            Tone(duration / 2, 1500 + 800.0 * right / 255);
        }

        internal void Tone(double duration, double hz)
        {
            milliseconds += duration;
            long end = (long)Math.Round(milliseconds * 48);
            byte[] pcm = new byte[checked((int)(end - samples) * 2)];
            double step = 2 * Math.PI * (hz + offset) / 48000;
            for (int i = 0; i < pcm.Length; i += 2)
            {
                short sample = (short)Math.Round(24000 * Math.Sin(phase));
                pcm[i] = (byte)sample;
                pcm[i + 1] = (byte)(sample >> 8);
                phase = (phase + step) % (2 * Math.PI);
            }
            wave.Write(pcm, 0, pcm.Length);
            samples = end;
        }
    }
}
