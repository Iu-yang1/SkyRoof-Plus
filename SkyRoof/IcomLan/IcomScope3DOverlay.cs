namespace SkyRoof
{
  internal readonly record struct IcomScope3DTuningDetails(double RitHz, double XitHz,
    double RxRate, double TxRate, bool Predict);
  internal readonly record struct IcomScope3DOverlay(float StartX,float StartAge,float EndX,float EndAge,Color Tint,float Height)
  {
    internal float? EndHeight { get; init; }
    internal static IcomScope3DOverlay[] Build(IcomScopeRenderSnapshot frame,IcomScopeGpuScene scene,IcomScopeGpuPlotState state)
    {
      if (scene.ReviewFrame!=null || frame.Frame is not { } rf || !rf.Geometry.IsValid || rf.OutOfRange) return [];
      var g=rf.Geometry;
      long offset=rf.Scope==1?scene.Tuning.SubOffset:scene.Tuning.MainOffset;
      var result=new List<IcomScope3DOverlay>();
      var details=scene.Tuning.Details;
      float X(double hz)=>(float)(((hz-offset-g.LowerFrequencyHz)/g.SpanHz-state.Start)/(state.End-state.Start));
      void Marker(double hz,Color color)
      {
        if (hz<=0 || !double.IsFinite(hz)) return;
        float x=X(hz);
        if (x<0 || x>1) return;
        result.Add(new(x,0,x,1,color,-0.295f));
        result.Add(new(x,0,x,0,color,-0.295f) { EndHeight=scene.Camera.Height-0.3f });
      }
      void Prediction(double hz,double rate,Color color)
      {
        if (!details.Predict || hz<=0 || !double.IsFinite(rate)) return;
        // Future strip: -0.20..0 is an explicitly separate 10-second
        // tangent forecast, not a measured sweep or an orbit propagation.
        for (int i=0;i<10;i++)
        {
          float a=X(hz+rate*i), b=X(hz+rate*(i+1));
          if(a<0 || a>1 || b<0 || b>1) continue;
          result.Add(new(a,-i*0.02f,b,-(i+1)*0.02f,color,-0.295f));
        }
      }
      Marker(scene.Tuning.ReceiveHz,Color.Cyan);
      Marker(scene.Tuning.TransmitHz,Color.OrangeRed);
      if(details.RitHz!=0) Marker(scene.Tuning.ReceiveHz-details.RitHz,Color.MediumSpringGreen);
      if(details.XitHz!=0) Marker(scene.Tuning.TransmitHz-details.XitHz,Color.Gold);
      if(state.CursorX>=0 && scene.Plot.Width>1)
      {
        float x=state.CursorX/(scene.Plot.Width-1f);
        result.Add(new(x,0,x,1,Color.White,-0.29f));
      }
      Prediction(scene.Tuning.ReceiveHz,details.RxRate,Color.Cyan);
      Prediction(scene.Tuning.TransmitHz,details.TxRate,Color.OrangeRed);
      return result.ToArray();
    }
  }
}
