using System.Drawing;
using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class IcomScopeGpuCapacityTests
{
  [Fact]
  public void ReplayReportedResizeSequenceDoesNotReallocateOnEachPixel()
  {
    int[] heights = [171,188,246,229,246,244,243,241,240,239,238,237,
      236,235,234,233,232,231,229,228,227,225,224,222,221,220,219,
      218,217,216,215,214,213,212,211,212,214,215,216,217,219,220,
      223,225,226,228,229,230,229,230,234,239,245,251,260,264,270,
      271,270,267,262,258,252,248,244,240,239,237,235,234,235,177,
      235,177,235,177,107,141];
    Size capacity = Size.Empty;
    int allocations=0;
    foreach (int height in heights)
    {
      var next=IcomScopeGpuCapacity.Grow(capacity,new Size(713,height));
      if (next!=capacity) allocations++;
      capacity=next;
      Assert.True(capacity.Width>=713 && capacity.Height>=height);
    }
    Assert.Equal(2,allocations);
  }

  [Fact]
  public void AlternatingFoldedHistoryAndReviewDoesNotReallocateAfterWarmup()
  {
    int capacity=0,allocations=0;
    foreach(int rows in Enumerable.Range(0,1000).Select(i=>i%2==0?240:294))
    {
      int next=IcomScopeGpuCapacity.GrowAxis(capacity,rows);
      if(next!=capacity) allocations++;
      capacity=next;
      Assert.True(capacity>=rows);
    }
    Assert.Equal(2,allocations);
    Assert.Equal(384,capacity);
  }

  [Theory]
  [InlineData(1920,1080)]
  [InlineData(3840,2160)]
  [InlineData(713,107)]
  public void CapacityNeverShrinksAndContainsRequestedRectangle(int width,int height)
  {
    var capacity=IcomScopeGpuCapacity.Grow(Size.Empty,new Size(width,height));
    Assert.InRange(capacity.Width,width,width+127);
    Assert.InRange(capacity.Height,height,height+127);
    Assert.Equal(capacity,IcomScopeGpuCapacity.Grow(capacity,new Size(1,1)));
  }
}
