using System.Drawing;
using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class IcomScope3DTests
{
    [Fact]
    public void InterpolationPreservesSamplesAndRejectsClippedBins()
    {
        byte[] values = new byte[475];
        values[237] = 160;
        var row = new IcomScopeWaterfallRow(values, 0, 1, 474, 0);
        Assert.True(IcomScope3DProjection.TrySample(row, 237, out float peak));
        Assert.Equal(160, peak);
        Assert.True(IcomScope3DProjection.TrySample(row, 237.5f, out float half));
        Assert.Equal(80, half);
        Assert.False(IcomScope3DProjection.TrySample(row, 0, out _));
        Assert.False(IcomScope3DProjection.TrySample(row, 474, out _));
        var shifted = row.TranslateFractional(0.5);
        Assert.True(IcomScope3DProjection.TrySample(shifted, 237.5f, out peak));
        Assert.Equal(160, peak);
    }

    [Theory]
    [InlineData(IcomScopeDisplayMode.Classic, 0)]
    [InlineData(IcomScopeDisplayMode.Surface3D, 120)]
    [InlineData(IcomScopeDisplayMode.Hybrid, 300)]
    [InlineData(IcomScopeDisplayMode.Triple, 200)]
    public void ModeGeometrySharesHistoryWithoutChangingTheRing(IcomScopeDisplayMode mode, int expectedHeight)
    {
        var rect = IcomScope3DProjection.SurfaceBounds(mode, new Rectangle(0, 20, 800, 120),
          new Rectangle(0, 160, 800, 300));
        Assert.Equal(expectedHeight, rect.Height);
    }

    [Fact]
    public void OrthographicPickingResolvesActualFrequencyAndAge()
    {
        var ring = new IcomScopeWaterfallRing();
        ring.Resize(40);
        var values = Enumerable.Repeat((byte)70, 475).ToArray();
        for (int i = 0; i < 40; i++) ring.Append(values, 0, DateTime.UnixEpoch.AddMilliseconds(i * 40));
        var camera = IcomScope3DCamera.Default with { Azimuth = 0, Elevation = 90 };
        var rect = new Rectangle(0, 0, 1200, 800);
        var projected = camera.Project(0.5f, 0.5f, 70, 1.5f);
        var point = new Point((int)Math.Round((projected.X + 1) * rect.Width / 2),
          (int)Math.Round((1 - projected.Y) * rect.Height / 2));
        Assert.True(IcomScope3DProjection.TryPick(ring.Snapshot(), camera, rect, point, (0, 1), out var hit));
        Assert.InRange(hit.Fraction, 0.499f, 0.501f);
        Assert.InRange(hit.Age, 0.498f, 0.502f);
        Assert.Equal(70, hit.Level, 2);
    }

    [Fact]
    public void InvalidSweepsHaveNoPickableSurfaceAndRetainTimestamps()
    {
        var ring = new IcomScopeWaterfallRing();
        ring.Resize(40);
        ring.Append(new byte[475], 0, DateTime.UnixEpoch, valid: false);
        var snapshot = ring.Snapshot();
        Assert.Equal(DateTime.UnixEpoch, snapshot.Rows[snapshot.Head].CapturedUtc);
        Assert.False(IcomScope3DProjection.TryPick(snapshot, IcomScope3DCamera.Default,
          new Rectangle(0, 0, 500, 400), new Point(250, 200), (0, 1), out _));
    }

    [Fact]
    public void TimelineUsesActualUtcAndDoesNotConnectAcrossOutage()
    {
        var ring = new IcomScopeWaterfallRing();
        ring.Resize(40);
        var data = new byte[475];
        ring.Append(data, 0, DateTime.UnixEpoch);
        ring.Append(data, 0, DateTime.UnixEpoch.AddSeconds(2));
        ring.Append(data, 0, DateTime.UnixEpoch.AddSeconds(2.04));
        var timeline = IcomScope3DHistoryTimeline.Build(ring.Snapshot());
        Assert.True(timeline.ConnectToOlder[0]);
        Assert.False(timeline.ConnectToOlder[1]);
        Assert.InRange(timeline.Ages[2] * timeline.Seconds, 2.039, 2.041);
    }

    [Fact]
    public void IcomPaletteHasBlackLowLevelAndRedPeak()
    {
        var palette = IcomLanSpectrumView.BuildPalette(IcomScopeWaterfallPalette.Icom);
        Assert.Equal(Color.Black.ToArgb(), palette[0]);
        Assert.Equal(Color.Red.ToArgb(), palette[160]);
        Assert.True(Color.FromArgb(palette[32]).B > 200);
        Assert.True(Color.FromArgb(palette[128]).R > 200);
    }
}
