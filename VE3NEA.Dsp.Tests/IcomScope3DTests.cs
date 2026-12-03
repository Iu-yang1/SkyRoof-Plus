using System.Drawing;
using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class IcomScope3DTests
{
    [Theory]
    [InlineData(0,34)]
    [InlineData(0,90)]
    [InlineData(45,34)]
    [InlineData(-55,65)]
    public void WideHistoryViewportFitsStableProjectedVolume(float azimuth,float elevation)
    {
      var camera=IcomScope3DCamera.Default with { Azimuth=azimuth, Elevation=elevation };
      var points=(from x in new[]{0f,1f}
                  from age in new[]{0f,1f}
                  from level in new[]{0f,160f}
                  select camera.Project(x,age,level,3.2f)).ToArray();
      Assert.All(points,p=>Assert.InRange(p.Y,-0.89f,0.96f));
      Assert.True(points.Max(p=>p.Y)-points.Min(p=>p.Y)>1.50f);
    }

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
    [InlineData(IcomScopeDisplayMode.Triple, 180)]
    public void ModeGeometrySharesHistoryWithoutChangingTheRing(IcomScopeDisplayMode mode, int expectedHeight)
    {
        var rect = IcomScope3DProjection.SurfaceBounds(mode, new Rectangle(0, 20, 800, 120),
          new Rectangle(0, 160, 800, 300));
        Assert.Equal(expectedHeight, rect.Height);
        if (mode == IcomScopeDisplayMode.Triple)
            Assert.Equal(160 + IcomScope3DProjection.TripleWaterfallHeight(300), rect.Top);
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
    public void TimelineScaleDoesNotChangeWhenRingWrapsOrOldestGapExpires()
    {
        var ring=new IcomScopeWaterfallRing();
        ring.Resize(40);
        var data=new byte[475];
        for(int i=0;i<80;i++)
        {
            ring.Append(data,0,DateTime.UnixEpoch.AddMilliseconds(i*33+(i>=3?2000:0)));
            var timeline=IcomScope3DHistoryTimeline.Build(ring.Snapshot());
            Assert.Equal(39/30.0,timeline.Seconds,8);
        }
    }

    [Fact]
    public void TemporalLodPreservesPeakAndUsesStableGroups()
    {
        var ring=new IcomScopeWaterfallRing();
        ring.Resize(240);
        for(int i=0;i<240;i++)
        {
            var data=new byte[475];
            if(i==237) data[237]=160;
            ring.Append(data,0,DateTime.UnixEpoch.AddMilliseconds(i*33));
        }
        var snapshot=ring.Snapshot();
        var mesh=IcomScope3DMesh.Build(snapshot,new Rectangle(0,0,475,80),(0,1));
        Assert.True(mesh.Groups.Length<240);
        Assert.Contains(Enumerable.Range(0,mesh.Groups.Length),i=>
          mesh.TrySample(snapshot,i,237,(0,1),out float level) && level==160);
    }

    [Fact]
    public void ResetAlignmentDoesNotChangeVerticalScaleOrSurfaceStyle()
    {
        var camera=IcomScope3DCamera.Default with { Azimuth=55,Zoom=2,Height=1.1f,Style=IcomScopeSurfaceStyle.Ridges };
        var aligned=camera.AlignedView();
        foreach(float age in new[]{0f,0.5f,1f})
          Assert.Equal(-0.5f,aligned.Project(0.25f,age,100,2).X,5);
        Assert.Equal(camera.Height,aligned.Height);
        Assert.Equal(camera.Style,aligned.Style);
        Assert.NotEqual(camera.Project(0.25f,0,100,2).X,camera.Project(0.25f,1,100,2).X);
    }

    [Theory]
    [InlineData(-55, 30, 1.1)]
    [InlineData(61, 37, 1.4)]
    [InlineData(25, 75, 0.8)]
    public void FreeCameraPickingRetainsPhysicalFrequency(float azimuth,float elevation,float zoom)
    {
        var ring=new IcomScopeWaterfallRing();
        ring.Resize(40);
        var data=Enumerable.Repeat((byte)70,475).ToArray();
        for(int i=0;i<40;i++) ring.Append(data,0,DateTime.UnixEpoch.AddMilliseconds(i*33));
        var camera=IcomScope3DCamera.Default with { Azimuth=azimuth,Elevation=elevation,Zoom=zoom,
          Pan=new System.Numerics.Vector2(0.1f,-0.08f) };
        var rect=new Rectangle(0,0,1200,800);
        var p=camera.Project(0.42f,0.44f,70,1.5f);
        var pixel=new Point((int)((p.X+1)*rect.Width/2),(int)((1-p.Y)*rect.Height/2));
        Assert.True(IcomScope3DProjection.TryPick(ring.Snapshot(),camera,rect,pixel,(0.2f,0.8f),out var hit));
        Assert.InRange(hit.Fraction,0.415f,0.425f);
        Assert.InRange(hit.Age,0.435f,0.445f);
    }

    [Fact]
    public void AbsoluteFrequencySelectionSurvivesZoomAndCenterChanges()
    {
        var frame=new IcomScopeFrame { Mode=1,FrequencyAHz=432000000,FrequencyBHz=432100000 };
        var axis=new IcomScopeFrequencyAxis(frame.Geometry,1000000,0.25,0.75);
        const long selected=433060000;
        Assert.Equal(0.7f,axis.Fraction(selected),5);
        Assert.Equal(selected,axis.Frequency(axis.Fraction(selected)));
        Assert.Equal(selected,axis.FrequencyAtPixel(700,new Rectangle(0,0,1001,100)));
        var moved=axis with { Start=0.5,End=1 };
        Assert.Equal(0.2f,moved.Fraction(selected),5);
        Assert.Equal(-1, moved.Fraction(433020000));
    }

    [Theory]
    [InlineData(IcomScopeDisplayMode.Hybrid)]
    [InlineData(IcomScopeDisplayMode.Triple)]
    [InlineData(IcomScopeDisplayMode.Surface3D)]
    public void SceneSelectionUsesAbsoluteFrequencyRegardlessOfCamera(IcomScopeDisplayMode mode)
    {
        var model=new IcomScopeRenderModel();
        model.Push(new IcomScopeFrame { Mode=1, FrequencyAHz=432000000, FrequencyBHz=432100000,
          Samples=new byte[475] });
        var frame=model.Snapshot();
        var scene=new IcomScopeGpuScene(new Rectangle(0,0,1001,100),new Rectangle(0,100,1001,100),
          new(432080000,0,0,0,null,null),
          new(null,default,0,0,1),new(2,0.5,1,false,frame.ZoomRevision,"Segoe UI",9,FontStyle.Regular))
        {
          DisplayMode=mode,Camera=IcomScope3DCamera.Default with { Azimuth=61,Elevation=37,Zoom=1.4f },
          Selection=new(432060000,12)
        };
        var state=IcomScopeGpuPlotState.FromSnapshot(frame,scene);
        Assert.Equal(0.7f,state.SliceFraction,5);
        Assert.Equal(700,state.CursorX);
        var shifted=scene with { Camera=scene.Camera with { Azimuth=-55,Pan=new(0.2f,-0.1f) } };
        Assert.Equal(state,IcomScopeGpuPlotState.FromSnapshot(frame,shifted));
        Assert.Equal(-1f,IcomScopeGpuPlotState.FromSnapshot(frame,scene with { Selection=new(433000000,12) }).SliceFraction);
    }

    [Fact]
    public void ReviewArchiveEvictsOldCheckpointsAndClearsOnGenerationChange()
    {
        var archive=new IcomScopeReviewArchive();
        var model=new IcomScopeRenderModel();
        model.SetHistoryRows(40);
        model.SetCpuRaster(false);
        for(int i=0;i<305;i++)
        {
            model.Push(new IcomScopeFrame { TimestampUtc=DateTime.UnixEpoch.AddSeconds(i),
                Mode=1,FrequencyAHz=432000000,FrequencyBHz=432050000,Samples=new byte[475] });
            archive.Add(model.Snapshot());
        }
        Assert.Equal(DateTime.UnixEpoch.AddSeconds(5),archive.At(DateTime.UnixEpoch,0)?.Frame?.TimestampUtc);
        Assert.Equal(DateTime.UnixEpoch.AddSeconds(100),archive.At(DateTime.UnixEpoch.AddSeconds(100),0)?.Frame?.TimestampUtc);
        model.Clear(1);
        archive.Add(model.Snapshot());
        Assert.Null(archive.At(DateTime.UnixEpoch,0));
    }

    [Fact]
    public void NarrowViewportKeepsSingleBinPeak()
    {
        var ring=new IcomScopeWaterfallRing();
        ring.Resize(40);
        var data=new byte[475]; data[213]=160;
        ring.Append(data,0,DateTime.UnixEpoch);
        var snapshot=ring.Snapshot();
        var mesh=IcomScope3DMesh.Build(snapshot,new Rectangle(0,0,100,100),(0,1));
        Assert.Equal(100,mesh.Columns);
        Assert.Contains(Enumerable.Range(0,mesh.Columns),i=>mesh.TrySample(snapshot,0,i,(0,1),out float level)&&level==160);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(80)]
    [InlineData(140)]
    public void HeightMappingCompressesFloorButPreservesFullScalePeak(int floor)
    {
        Assert.Equal(24f,IcomScope3DProjection.DisplayLevel(floor,floor));
        Assert.Equal(160f,IcomScope3DProjection.DisplayLevel(160,floor),4);
        Assert.InRange(IcomScope3DProjection.DisplayLevel(floor+2,floor)-24f,0,2);
        float previous=0;
        for(int raw=0;raw<=160;raw++)
        {
            float height=IcomScope3DProjection.DisplayLevel(raw,floor);
            Assert.True(height>=previous);
            previous=height;
        }
        Assert.True(IcomScope3DProjection.DisplayLevel(Math.Min(160,floor+16),floor)>32);
    }

    [Fact]
    public void RecentBurstIsVisibleBeforeInterpolationSettles()
    {
        var ring=new IcomScopeWaterfallRing();
        ring.Resize(240);
        for(int i=0;i<240;i++)
        {
            var row=new byte[475];
            if(i==239) row[213]=160;
            ring.Append(row,0,DateTime.UnixEpoch.AddMilliseconds(i*33));
        }
        var snapshot=ring.Snapshot();
        var mesh=IcomScope3DMesh.Build(snapshot,new Rectangle(0,0,475,80),(0,1),1);
        Assert.Equal(0f,mesh.RenderAge(0));
        Assert.All(mesh.Groups.Take(8),g=>Assert.Equal(1,g.Count));
        Assert.True(mesh.TrySample(snapshot,0,213,(0,1),out float peak));
        Assert.Equal(160,peak);
        Assert.Equal(mesh.Lag,mesh.ShiftForLag(1),5);
    }

    [Fact]
    public void ShiftedSingleBinPeakSurvivesFullBandwidthSampling()
    {
        var ring=new IcomScopeWaterfallRing();
        ring.Resize(40);
        var row=new byte[475]; row[213]=160;
        ring.Append(row,0,DateTime.UnixEpoch);
        var snapshot=ring.Snapshot();
        snapshot.Rows[snapshot.Head]=snapshot.Rows[snapshot.Head].TranslateFractional(0.5);
        var mesh=IcomScope3DMesh.Build(snapshot,new Rectangle(0,0,475,80),(0,1));
        Assert.Contains(Enumerable.Range(0,mesh.Columns),i=>mesh.TrySample(snapshot,0,i,(0,1),out float peak)&&peak==160);
    }

    [Fact]
    public void FrequencyLabelsSuppressNearbyTicksButRetainDistinctTuningRolesAndForecast()
    {
        var frame=new IcomScopeFrame { Mode=1,FrequencyAHz=432000000,FrequencyBHz=432100000 };
        var axis=new IcomScopeFrequencyAxis(frame.Geometry,0,0,1);
        IcomScope3DOverlay Guide(long hz,Color color,string caption)
        {
            float x=axis.Fraction(hz);
            return new(x,0,x,0,color,-0.295f) { Label=caption };
        }
        IcomScope3DOverlay[] guides=[
            Guide(432050100,Color.Cyan,"RX 432.050100"),
            Guide(432050100,Color.OrangeRed,"TX 432.050100"),
            Guide(432050125,Color.MediumSpringGreen,"RIT base 432.050125"),
            new(0.5f,0,0.6f,-IcomScope3DOverlay.FutureDepth,Color.Cyan,-0.292f)];
        var entries=IcomScope3DAxisLabels.Entries(new(IcomScope3DCamera.Default,0,guides,axis,0.12f),4);
        Assert.Contains(entries,x=>x.Text=="RX/TX 432.050100" && x.Priority==100);
        Assert.Contains(entries,x=>x.Text=="RIT base 432.050125" && x.Priority==100);
        Assert.Contains(entries,x=>x.Text=="Orekit +10 s" && x.Priority==80);
        Assert.DoesNotContain(entries,x=>x.Text=="432.050000");
        Assert.Contains(entries,x=>x.Text=="432.025000" && x.Priority==10);
        Assert.Equal(7,entries.Length);
    }

    [Fact]
    public void FrequencyLabelToleranceScalesWithVisibleTickInterval()
    {
        var frame=new IcomScopeFrame { Mode=1,FrequencyAHz=432000000,FrequencyBHz=432100000 };
        var axis=new IcomScopeFrequencyAxis(frame.Geometry,0,0.5,0.504);
        float x=axis.Fraction(432050120);
        IcomScope3DOverlay[] guides=[new(x,0,x,0,Color.Cyan,-0.295f) { Label="RX 432.050120" }];
        var entries=IcomScope3DAxisLabels.Entries(new(IcomScope3DCamera.Default,0,guides,axis,0.12f),4);
        Assert.DoesNotContain(entries,e=>e.Text=="432.050100");
        Assert.Contains(entries,e=>e.Text=="432.050200");
        Assert.Contains(entries,e=>e.Text=="432.050000");
    }

    [Fact]
    public void ProjectedLabelCollisionKeepsHighestPriorityAndOriginalAtlasRow()
    {
        IcomScope3DLabel[] entries=[
            new("tick",Color.White,0.5f,0,0,10),
            new("RX",Color.Cyan,0.5f,0,0,100),
            new("forecast",Color.LightSkyBlue,0.51f,0,0,80)];
        var labels=IcomScope3DAxisLabels.Layout(new Rectangle(0,0,400,200),
            IcomScope3DCamera.Default,entries,new[]{100,100,100},23,100).ToArray();
        Assert.Equal(1,Assert.Single(labels).Row);
    }

    [Theory]
    [InlineData(96)]
    [InlineData(144)]
    public void OutlinedTextRetainsTransparentBackgroundAndContrastingPixels(int dpi)
    {
        using var bitmap=new Bitmap(240,48);
        using var font=new Font("Segoe UI",14f*dpi/96,FontStyle.Regular,GraphicsUnit.Pixel);
        using(var graphics=Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);
            IcomScope3DAxisLabels.DrawOutlinedText(graphics,"RX 437.791629",font,
                new Rectangle(Point.Empty,bitmap.Size),Color.White,dpi);
        }
        Assert.Equal(0,bitmap.GetPixel(0,0).A);
        var pixels=Enumerable.Range(0,bitmap.Width*bitmap.Height)
            .Select(i=>bitmap.GetPixel(i%bitmap.Width,i/bitmap.Width)).ToArray();
        Assert.Contains(pixels,p=>p.A>200 && p.R>200 && p.G>200 && p.B>200);
        Assert.Contains(pixels,p=>p.A>100 && p.R<70 && p.G<70 && p.B<70);
        Assert.Contains(pixels,p=>p.A==0);
    }

    [Theory]
    [InlineData(100,100)]
    [InlineData(475,475)]
    [InlineData(864,949)]
    [InlineData(950,949)]
    [InlineData(1440,1423)]
    [InlineData(1920,1897)]
    public void MeshDensityUsesAvailableDisplayPixelsWithoutChangingNativeBins(int width,int expected)
    {
        var ring=new IcomScopeWaterfallRing();
        ring.Resize(40);
        var data=new byte[475];
        data[213]=160;
        ring.Append(data,0,DateTime.UnixEpoch);
        var history=ring.Snapshot();
        var mesh=IcomScope3DMesh.Build(history,new Rectangle(0,0,width,400),(0,1));
        Assert.Equal(expected,mesh.Columns);
        Assert.Equal(475,history.Rows[history.Head].Samples.Length);
        Assert.Contains(Enumerable.Range(0,mesh.Columns),
            i=>mesh.TrySample(history,0,i,(0,1),out float value)&&value==160);
    }

    [Fact]
    public void CubicInterpolationIsMonotoneAndDoesNotOvershootAtSharpPeaks()
    {
        float previous=0;
        for(int i=0;i<=100;i++)
        {
            float t=i/100f;
            float v=IcomScope3DProjection.Interpolate(0,0,160,0,t);
            Assert.InRange(v,previous,160);
            Assert.Equal(20+20*t,IcomScope3DProjection.Interpolate(0,20,40,60,t),4);
            previous=v;
        }
        Assert.Equal(160,previous);
        Assert.Equal(80,IcomScope3DProjection.Interpolate(0,0,160,0,0.5f));
    }

    [Fact]
    public void SupersampledFractionallyShiftedPeakKeepsItsOriginalHeight()
    {
        var ring=new IcomScopeWaterfallRing();
        ring.Resize(40);
        var data=new byte[475];
        data[213]=160;
        ring.Append(data,0,DateTime.UnixEpoch);
        ring.ShiftFractional(0.37);
        var history=ring.Snapshot();
        var mesh=IcomScope3DMesh.Build(history,new Rectangle(0,0,1920,600),(0,1));
        Assert.Contains(Enumerable.Range(0,mesh.Columns),
            i=>mesh.TrySample(history,0,i,(0,1),out float value)&&value==160);
    }

    [Fact]
    public void ClosedLodBucketDoesNotChangeWhenNextSweepArrives()
    {
        var ring=new IcomScopeWaterfallRing();
        ring.Resize(240);
        for(int i=0;i<240;i++)
        {
            var data=new byte[475];
            data[237]=(byte)(i%160);
            ring.Append(data,0,DateTime.UnixEpoch.AddMilliseconds(i*33));
        }
        var before=ring.Snapshot();
        var rect=new Rectangle(0,0,475,80);
        var a=IcomScope3DMesh.Build(before,rect,(0,1));
        int index=Array.FindIndex(a.Groups,g=>g.First==16);
        Assert.True(index>=0);
        var group=a.Groups[index];
        Assert.Equal(8,group.Count);
        Assert.True(a.TrySample(before,index,237,(0,1),out float peak));
        ring.Append(new byte[475],0,DateTime.UnixEpoch.AddMilliseconds(240*33));
        var after=ring.Snapshot();
        var b=IcomScope3DMesh.Build(after,rect,(0,1));
        int next=Array.FindIndex(b.Groups,g=>after.SweepNumber-g.First==before.SweepNumber-group.First);
        Assert.True(next>=0);
        Assert.Equal(group.Count,b.Groups[next].Count);
        Assert.True(b.TrySample(after,next,237,(0,1),out float nextPeak));
        Assert.Equal(peak,nextPeak);
        Assert.Equal(0.033,(b.Groups[next].Age-group.Age)*b.Seconds,5);
    }

    [Fact]
    public void ParentPaintRegionPreservesGapsBetweenGpuPanels()
    {
        using var region=IcomScopePaintOwnership.CreateChromeRegion(new Rectangle(0,0,400,400),
            new Point(10,10),new Rectangle(0,0,100,30),new Rectangle(0,50,100,40),
            new Rectangle(0,110,100,80));
        Assert.False(region.IsVisible(20,20));
        Assert.False(region.IsVisible(20,70));
        Assert.False(region.IsVisible(20,130));
        Assert.True(region.IsVisible(20,50));
        Assert.True(region.IsVisible(20,110));
    }

    [Fact]
    public void IcomPaletteHasBlackLowLevelAndRedPeak()
    {
        var palette = IcomLanSpectrumView.BuildPalette(IcomScopeWaterfallPalette.Icom);
        Assert.Equal(Color.Black.ToArgb(), palette[0]);
        Assert.Equal(Color.Red.ToArgb(), palette[160]);
        Assert.True(Color.FromArgb(palette[32]).B > 200);
        Assert.True(Color.FromArgb(palette[128]).R > 200);
        Assert.Equal(Color.Cyan.ToArgb(),palette[72]);
        Assert.Equal(Color.DarkOrange.ToArgb(),palette[144]);
    }
}
