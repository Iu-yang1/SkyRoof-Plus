using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class IcomScopeFocusLayoutTests
{
  [Theory]
  [InlineData(96,36)]
  [InlineData(120,45)]
  [InlineData(144,54)]
  [InlineData(192,72)]
  public void FoldReclaimsSpaceAndExtendsHistory(int dpi,int rowHeight)
  {
    var layout = IcomScopeFocusLayout.Calculate(rowHeight,dpi,240);
    Assert.True(layout.CollapsedHeight < layout.ExpandedHeight);
    Assert.InRange(layout.ExtendedRows, 292, 294);
    Assert.Equal(240,layout.NormalRows);
    Assert.Equal(800,IcomScopeFocusLayout.Calculate(rowHeight,dpi,800).ExtendedRows);
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void FoldRevealsReservedSweepsWithoutResetOrCopyingSamples(bool cpu)
  {
    var ring = new IcomScopeWaterfallRing();
    ring.Resize(80);
    ring.SetCpuRaster(cpu);
    for (int i=1;i<=100;i++)
      ring.Append(Enumerable.Repeat((byte)i,475).ToArray(),20,DateTime.UnixEpoch.AddMilliseconds(i*33));
    var normal = ring.Snapshot(40);
    var folded = ring.Snapshot(80);
    Assert.Equal(normal.Epoch,folded.Epoch);
    Assert.Equal(normal.SweepNumber,folded.SweepNumber);
    Assert.Equal(40,normal.Rows.Length);
    Assert.Equal(80,folded.Rows.Length);
    Assert.Same(normal.Rows[normal.Head].Samples,folded.Rows[folded.Head].Samples);
    Assert.Equal((byte)21,folded.Rows[(folded.Head+79)%80].Samples[0]);
    Assert.Same(normal.Rows,ring.Snapshot(40).Rows);
    ring.Append(Enumerable.Repeat((byte)101,475).ToArray(),20);
    var next = ring.Snapshot(40);
    Assert.Equal((normal.Head+39)%40,next.Head);
    Assert.Same(normal.Rows[normal.Head].Samples,next.Rows[normal.Head].Samples);
    Assert.Equal(cpu?40:0,next.Colors.Length);
    ring.ResizePreserving(120);
    var grown = ring.Snapshot();
    Assert.Equal(next.Epoch,grown.Epoch);
    Assert.Equal(next.SweepNumber,grown.SweepNumber);
    Assert.Same(next.Rows[next.Head].Samples,grown.Rows[grown.Head].Samples);
    Assert.Equal((byte)22,grown.Rows[(grown.Head+79)%120].Samples[0]);
    Assert.Equal(0,grown.Rows[(grown.Head+80)%120].End);
  }
}
