using SkyRoof.Telemetry;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class Arica2PartialJpegTests
{
    [Fact]
    public void CameraHeaderAndNeutralIntervalsDecodeAcrossWrapWithErasure()
    {
        var jpeg = new List<byte>(Arica2PartialJpeg.CameraHeader());
        Assert.Equal(595, jpeg.Count);
        var neutral = Enumerable.Range(0, 10).SelectMany(_ => new byte[] { 0x28, 0xA0, 0x02, 0x8A, 0 }).ToArray();
        for (int i = 0; i < 120; i++)
        {
            jpeg.AddRange(neutral);
            jpeg.Add(255);
            jpeg.Add(i == 119 ? (byte)217 : (byte)(208 + i % 8));
        }

        var ring = new int[325 * 97];
        const int origin = 324 * 97 + 33;
        int pos = origin, markers = 0;
        void Put(int value) => ring[pos++ % ring.Length] = value;
        for (int i = 0; i < jpeg.Count; i++)
        {
            if (i % 96 == 0) Put(markers);
            Put(jpeg[i]);
            if (i > 595 && jpeg[i - 1] == 255 && jpeg[i] is >= 208 and <= 215) markers++;
        }
        var full = Assert.IsType<Arica2PartialImage>(Arica2PartialJpeg.Recover(ring));
        Assert.Equal(120, full.RecoveredCount);
        Assert.True(full.EndObserved);
        Assert.Equal(jpeg.ToArray(), full.Jpeg);

        foreach (int packet in new[] { 10, 20, 30 })
            Array.Fill(ring, -1, (packet - 1) * 97, 97);
        var partial = Assert.IsType<Arica2PartialImage>(Arica2PartialJpeg.Recover(ring));
        Assert.Equal(110, partial.RecoveredCount);
        Assert.False(partial.AllIntervalsObserved);
        Assert.True(partial.EndObserved);
        using var stream = new MemoryStream(partial.Jpeg);
        using var image = System.Drawing.Image.FromStream(stream, false, true);
        using var bitmap = new System.Drawing.Bitmap(image);
        Assert.Equal(640, bitmap.Width);
        Assert.Equal(480, bitmap.Height);
        Assert.Equal(System.Drawing.Color.FromArgb(128, 128, 128).ToArgb(), bitmap.GetPixel(10, 10).ToArgb());
    }
}
