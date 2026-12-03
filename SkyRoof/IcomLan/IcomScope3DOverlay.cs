namespace SkyRoof
{
  internal readonly record struct IcomScope3DTuningDetails(double RitHz,double XitHz,IcomScopeOrbitForecast? Forecast)
  {
    internal string? PredictionStatus { get; init; }
  }
  internal readonly record struct IcomScope3DOverlay(float StartX,float StartAge,float EndX,float EndAge,Color Tint,float Height)
  {
    internal float? EndHeight { get; init; }
    internal string? Label { get; init; }
    internal const float FutureDepth=0.2f;

    internal static IcomScope3DOverlay[] Build(IcomScopeRenderSnapshot frame,IcomScopeGpuScene scene,IcomScopeGpuPlotState state)
    {
      if (scene.ReviewFrame!=null || frame.Frame is not { } rf || !rf.Geometry.IsValid || rf.OutOfRange) return [];
      var g=rf.Geometry;
      long offset=rf.Scope==1?scene.Tuning.SubOffset:scene.Tuning.MainOffset;
      var result=new List<IcomScope3DOverlay>();
      var details=scene.Details;
      float X(double hz)=>(float)(((hz-offset-g.LowerFrequencyHz)/g.SpanHz-state.Start)/(state.End-state.Start));
      void Marker(double hz,Color color,string name)
      {
        if (hz<=0 || !double.IsFinite(hz)) return;
        float x=X(hz);
        if (x<0 || x>1) return;
        result.Add(new(x,0,x,1,color,-0.295f));
        result.Add(new(x,0,x,0,color,-0.295f)
        { EndHeight=scene.Camera.Height-0.3f,Label=$"{name} {hz/1e6:0.000000}" });
      }
      var hardware=scene.Tuning.HardwareFilter;
      double rx=hardware is {Scope:0} && rf.Scope==0?hardware.LiveDial(g)+offset:scene.Tuning.ReceiveHz;
      double tx=hardware is {Scope:1} && rf.Scope==1?hardware.LiveDial(g)+offset:scene.Tuning.TransmitHz;
      Marker(rx,Color.Cyan,"RX");
      Marker(tx,Color.OrangeRed,"TX");
      if(details.RitHz!=0 && scene.Tuning.ReceiveHz>0)
        Marker(scene.Tuning.ReceiveHz-details.RitHz,Color.MediumSpringGreen,"RIT base");
      if(details.XitHz!=0 && scene.Tuning.TransmitHz>0)
        Marker(scene.Tuning.TransmitHz-details.XitHz,Color.Gold,"XIT base");

      if(scene.Held || details.Forecast is not { } forecast) return result.ToArray();
      for(int i=0;i<IcomScopeOrbitForecast.HorizonSeconds*2;i++)
      {
        double seconds=i*0.5;
        if(!forecast.TryAt(rf.TimestampUtc.AddSeconds(seconds),out var a) ||
          !forecast.TryAt(rf.TimestampUtc.AddSeconds(seconds+0.5),out var b)) continue;
        float t0=(float)(-seconds/IcomScopeOrbitForecast.HorizonSeconds)*FutureDepth;
        float t1=t0-FutureDepth/(IcomScopeOrbitForecast.HorizonSeconds*2);
        if(forecast.Request.Tuning.RxCorrection && a.Rx>0 && b.Rx>0)
          AddForecast(result,(X(a.Rx),t0),(X(b.Rx),t1),Color.Cyan);
        if(forecast.Request.Tuning.TxCorrection && a.Tx>0 && b.Tx>0)
          AddForecast(result,(X(a.Tx),t0),(X(b.Tx),t1),Color.OrangeRed);
      }
      return result.ToArray();
    }

    private static void AddForecast(List<IcomScope3DOverlay> result,(float X,float Age) a,
      (float X,float Age) b,Color color)
    {
      if(!float.IsFinite(a.X) || !float.IsFinite(b.X) || Math.Max(a.X,b.X)<0 || Math.Min(a.X,b.X)>1) return;
      float dx=b.X-a.X;
      float lo=0,hi=1;
      if(dx!=0)
      {
        float u=-a.X/dx,v=(1-a.X)/dx;
        lo=Math.Max(0,Math.Min(u,v)); hi=Math.Min(1,Math.Max(u,v));
      }
      if(lo>hi) return;
      result.Add(new(Math.Clamp(a.X+dx*lo,0,1),a.Age+(b.Age-a.Age)*lo,
        Math.Clamp(a.X+dx*hi,0,1),a.Age+(b.Age-a.Age)*hi,color,0.05f));
    }
  }
}
