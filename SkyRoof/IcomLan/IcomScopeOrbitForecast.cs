using SkyRoof.Orbit.Contracts;

namespace SkyRoof
{
  internal readonly record struct IcomScopeForecastTuning(double RxHz, double TxHz, double RitHz,
    double XitHz, double RxManualHz, double TxManualHz)
  {
    internal bool RxCorrection { get; init; }
    internal bool TxCorrection { get; init; }
    internal (double Rx,double Tx) At(double factor) =>
      (RxHz>0 ? RadioLinkMath.CorrectDownlink(RxHz,RxCorrection?factor:0,RitHz,RxManualHz) : 0,
       RadioLinkMath.CorrectUplink(TxHz,TxCorrection?factor:0,XitHz,TxManualHz));


  }

  internal sealed record IcomScopeForecastRequest(IOrbitTrack Track,GroundStationSpec Site,IcomScopeForecastTuning Tuning);
  internal readonly record struct IcomScopeForecastPoint(DateTime Utc,double Rx,double Tx,bool Valid);
  internal sealed record IcomScopeOrbitForecast(IcomScopeForecastRequest Request,IcomScopeForecastPoint[] Points)
  {
    internal const int HorizonSeconds=10;
    internal static IcomScopeOrbitForecast Calculate(IcomScopeForecastRequest request,DateTime now)
    {
      // Cover the displayed sweep timestamp as well as the next ten seconds.
      var samples=new IcomScopeForecastPoint[31];
      for(int i=0;i<samples.Length;i++)
      {
        DateTime utc=now.AddSeconds(-2+i*0.5);
        var observation=request.Track.Observe(request.Site,new DateTimeOffset(utc));
        double factor=observation.RangeRateMetresPerSecond/RadioLinkMath.SpeedOfLightMetresPerSecond;
        var (rx,tx)=request.Tuning.At(factor);
        bool valid=observation.ElevationDegrees>=0 && double.IsFinite(factor) && double.IsFinite(rx) && double.IsFinite(tx);
        samples[i]=new(utc,rx,tx,valid);
      }
      return new(request,samples);
    }

    internal bool TryAt(DateTime utc,out IcomScopeForecastPoint point)
    {
      point=default;
      if(Points.Length<2 || utc<Points[0].Utc || utc>Points[^1].Utc) return false;
      double index=(utc-Points[0].Utc).TotalSeconds*2;
      int a=Math.Min((int)Math.Floor(index),Points.Length-2);
      var left=Points[a]; var right=Points[a+1];
      double t=index-a;
      if(!left.Valid || !right.Valid) return false;
      point=new(utc,left.Rx+(right.Rx-left.Rx)*t,left.Tx+(right.Tx-left.Tx)*t,true);
      return true;
    }
  }

}
