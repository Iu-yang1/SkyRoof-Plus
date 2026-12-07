using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class SstvGraphicAndRfTests
{
    [Fact]
    public void GraphicsRoundTripPreservesLayerOrderAndKey()
    {
        using var source = new Bitmap(4, 4);
        using var stream = new MemoryStream();
        source.Save(stream, ImageFormat.Png);
        var layers = Enumerable.Repeat(new SstvExchangeCaption("", 4, 4, 6, "#123456"), 8).ToArray();
        var graphics = new[] {
            new SstvGraphicLayer { Kind = "ellipse", Opacity = 120 },
            new SstvGraphicLayer { Kind = "image", KeyColor = "#00ff00", KeyTolerance = 8, Png = stream.ToArray() }
        };
        var draft = new SstvExchange(1, "Graphics", new("Martin 1", layers, "", false, false, null, graphics), null);
        var restored = SstvExchange.Parse(draft.Serialize()).Template!.Graphics!;
        Assert.Equal("ellipse", restored[0].Kind);
        Assert.Equal(120, restored[0].Opacity);
        Assert.Equal("#00ff00", restored[1].KeyColor);
        Assert.Equal(8, restored[1].KeyTolerance);
        Assert.Equal(graphics[1].Png, restored[1].Png);
        graphics[0].Width = float.NaN;
        Assert.Throws<InvalidDataException>(() => draft.Serialize());
    }

    [Fact]
    public void TransparentKeyRevealsUnderlyingShape()
    {
        using var source = new Bitmap(20, 20);
        using (var g = Graphics.FromImage(source))
        {
            g.Clear(Color.Lime);
            g.FillRectangle(Brushes.Red, 10, 0, 10, 20);
        }
        using var stream = new MemoryStream();
        source.Save(stream, ImageFormat.Png);
        using var target = new Bitmap(100, 100);
        using (var g = Graphics.FromImage(target))
        {
            g.Clear(Color.Blue);
            SstvGraphicRenderer.Draw(g, target.Size, new[] {
                new SstvGraphicLayer { X = 0, Y = 0, Width = 100, Height = 100, Color = "#ffffff" },
                new SstvGraphicLayer { Kind = "image", X = 0, Y = 0, Width = 100, Height = 100,
                    Png = stream.ToArray(), KeyColor = "#00ff00" }
            });
        }
        var left = target.GetPixel(20, 50);
        var right = target.GetPixel(80, 50);
        Assert.True(left.R > 240 && left.G > 240 && left.B > 240);
        Assert.True(right.R > 240 && right.G < 15 && right.B < 15);
    }

    [Theory]
    [InlineData("USB", 435000150)]
    [InlineData("LSB", 434999850)]
    [InlineData("USB-D", 435000150)]
    public void SyncObservationUsesActualSsbSideband(string mode, double expected)
    {
        var before = Snapshot(mode, 1000);
        var after = Snapshot(mode, 2000);
        var observation = new SstvTimedFrequencyObservation("rx", 48000,
            DateTimeOffset.FromUnixTimeMilliseconds(1750).UtcDateTime, 150, 0);
        var (rf, utc) = SstvRfTuneGeometry.FromReadbacks(observation, 250, before, after);
        Assert.Equal(expected, rf);
        Assert.Equal(1500L, utc);
        after.TransactionEpoch++;
        Assert.Throws<InvalidOperationException>(() => SstvRfTuneGeometry.FromReadbacks(observation, 250, before, after));
    }

    [Fact]
    public void FmAndStaleCatDoNotProduceRfCoordinates()
    {
        var observation = new SstvTimedFrequencyObservation("rx", 48000,
            DateTimeOffset.FromUnixTimeMilliseconds(1750).UtcDateTime, 150, 0);
        Assert.Throws<InvalidOperationException>(() => SstvRfTuneGeometry.FromReadbacks(observation, 0, Snapshot("FM", 1000), Snapshot("FM", 2000)));
        Assert.Throws<InvalidOperationException>(() => SstvRfTuneGeometry.FromReadbacks(observation, 0, Snapshot("USB", 1800), Snapshot("USB", 2000)));
    }

    private static DeviceSnapshot Snapshot(string mode, long utc) => new()
    {
        RxMode = mode, RxFrequencyHz = 435000000, RxReadbackUtcMilliseconds = utc, TransactionEpoch = 1
    };
}
