using System.Drawing;
using SkyRoof;
using SkyRoof.Orbit.Contracts;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class IcomScopeOrbitForecastTests
{
    private sealed class CurvedTrack : IOrbitTrack
    {
        internal int Calls;
        public int NoradNumber=>1;
        public OrbitState PredictTeme(DateTimeOffset utc)=>throw new NotSupportedException();
        public OrbitGeodetic PredictGeodetic(DateTimeOffset utc)=>throw new NotSupportedException();
        public OrbitObservation Observe(GroundStationSpec ground,DateTimeOffset utc)
        {
            Calls++;
            double t=(utc-DateTimeOffset.UnixEpoch).TotalSeconds;
            return new(utc,0,t<9?30:-1,1000000,100*t*t,"ITRF","test");
        }
    }

    [Fact]
    public void EpochPropagationUsesNonlinearRangeRateAndActualCorrectionOrder()
    {
        var track=new CurvedTrack();
        var tuning=new IcomScopeForecastTuning(432080000,145900000,100,-50,20,-10)
          { RxCorrection=true,TxCorrection=true };
        var request=new IcomScopeForecastRequest(track,new(25,115,50),tuning);
        var result=IcomScopeOrbitForecast.Calculate(request,DateTime.UnixEpoch);
        Assert.Equal(31,track.Calls);
        Assert.True(result.TryAt(DateTime.UnixEpoch.AddSeconds(2),out var a));
        Assert.True(result.TryAt(DateTime.UnixEpoch.AddSeconds(4),out var b));
        var expected=tuning.At(1600/RadioLinkMath.SpeedOfLightMetresPerSecond);
        Assert.Equal(expected.Rx,b.Rx,5);
        Assert.Equal(expected.Tx,b.Tx,5);
        Assert.True(a.Rx>b.Rx);
        Assert.True(a.Tx<b.Tx);
        Assert.False(result.TryAt(DateTime.UnixEpoch.AddSeconds(10),out _));
        Assert.False(result.TryAt(DateTime.UnixEpoch.AddSeconds(-3),out _));
    }

    [Fact]
    public void DisabledCorrectionRetainsManualTuningWithoutDoppler()
    {
        var tuning=new IcomScopeForecastTuning(432080000,145900000,100,-50,20,-10);
        Assert.Equal((432080120d,145899940d),tuning.At(0.001));
    }

    [Fact]
    public void MarkerLabelsAndForecastUseSameAbsoluteAxis()
    {
        var track=new CurvedTrack();
        var tuning=new IcomScopeForecastTuning(432080000,432090000,100,-50,0,0)
          { RxCorrection=true,TxCorrection=true };
        var forecast=IcomScopeOrbitForecast.Calculate(new(track,new(25,115,50),tuning),DateTime.UnixEpoch);
        var model=new IcomScopeRenderModel();
        model.Push(new IcomScopeFrame { Mode=1,FrequencyAHz=432000000,FrequencyBHz=432100000,
          TimestampUtc=DateTime.UnixEpoch,Samples=new byte[475] });
        var frame=model.Snapshot();
        var scene=new IcomScopeGpuScene(new Rectangle(0,0,1001,100),Rectangle.Empty,
          new(432080100,432089950,0,0,null,null,new(2400,1200,500,15000)),
          new(null,default,0,0,1),new(1,0.5,1,false,frame.ZoomRevision,"Segoe UI",9,FontStyle.Regular))
        { DisplayMode=IcomScopeDisplayMode.Hybrid, Details=new(100,-50,forecast) };
        var state=IcomScopeGpuPlotState.FromSnapshot(frame,scene);
        var guides=IcomScope3DOverlay.Build(frame,scene,state);
        Assert.Contains(guides,x=>x.Label?.StartsWith("RX ")==true);
        Assert.Contains(guides,x=>x.Label?.StartsWith("TX ")==true);
        Assert.Contains(guides,x=>x.Label?.StartsWith("RIT base ")==true);
        Assert.Contains(guides,x=>x.Label?.StartsWith("XIT base ")==true);
        Assert.Contains(guides,x=>x.EndAge<0);
        Assert.DoesNotContain(IcomScope3DOverlay.Build(frame,scene with { Held=true },state),x=>x.EndAge<0);
        Assert.Empty(IcomScope3DOverlay.Build(frame,scene with { ReviewFrame=frame },state));
    }
}
