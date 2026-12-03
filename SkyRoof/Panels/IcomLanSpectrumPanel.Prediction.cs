namespace SkyRoof
{
  public sealed partial class IcomLanSpectrumPanel
  {
    private void RefreshScopePrediction(RadioLink link)
    {
      bool satellite=!link.IsTerrestrial && link.SatCust!=null;
      bool rxCorrection=satellite && link.DownlinkDopplerCorrectionEnabled;
      bool txCorrection=satellite && link.UplinkDopplerCorrectionEnabled;
      double rit=link.RitEnabled?link.RitOffset:0;
      IcomScopeForecastRequest? request=null;
      if(SpectrumView.DisplayMode!=IcomScopeDisplayMode.Classic && satellite &&
        (rxCorrection||txCorrection) && link.Sat?.Tracker.PredictionTrack is { } track)
        request=new(track,ctx.GroupPasses.PredictionSite,IcomScopeForecastTuning.FromLink(link));
      var forecast=scopeForecast.Poll(request,DateTime.UtcNow);
      SpectrumView.Set3DTuningDetails(new(rit*(rxCorrection?1-link.DopplerFactor:1),link.XitOffset,forecast));
    }
  }
}
