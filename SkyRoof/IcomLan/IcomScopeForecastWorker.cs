namespace SkyRoof
{
  // Single in-flight calculation, no queue or UI-thread orbit propagation.
  // Results from a replaced satellite, QTH or tuning state are discarded.
  internal sealed class IcomScopeForecastWorker
  {
    private Task? pending;
    private IcomScopeOrbitForecast? completed;
    private IcomScopeOrbitForecast? latest;
    private DateTime lastStarted=DateTime.MinValue;
    private IcomScopeForecastRequest? lastRequest;
    internal IcomScopeOrbitForecast? Poll(IcomScopeForecastRequest? request,DateTime now)
    {
      if(pending is { IsCompleted:true })
      {
        latest=Volatile.Read(ref completed);
        pending=null;
      }
      if(request==null) { latest=null; lastRequest=null; return null; }
      if(pending==null && (lastRequest!=request || now-lastStarted>=TimeSpan.FromSeconds(1)))
      {
        lastRequest=request;
        lastStarted=now;
        pending=Task.Run(()=>Volatile.Write(ref completed,Compute(request,now)));
      }
      return latest?.Request==request && latest.TryAt(now,out _) ? latest : null;
    }

    private static IcomScopeOrbitForecast? Compute(IcomScopeForecastRequest request,DateTime now)
    {
      try { return IcomScopeOrbitForecast.Calculate(request,now); }
      catch(Exception ex)
      {
        Serilog.Log.Debug(ex,"Scope Orekit prediction unavailable");
        return null;
      }
    }
  }
}
