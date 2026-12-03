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
        request=new(track,ctx.GroupPasses.PredictionSite,CaptureForecastTuning(link));
      var forecast=scopeForecast.Poll(request,DateTime.UtcNow);
      string status = !satellite ? SettingsLanguage.Text("未跟踪卫星", "no satellite tracking") :
        !rxCorrection && !txCorrection ? SettingsLanguage.Text("多普勒补偿关闭", "Doppler correction off") :
        request == null ? SettingsLanguage.Text("轨道未就绪", "orbit not ready") :
        forecast == null ? SettingsLanguage.Text("等待有效预测", "waiting for valid forecast") :
        SettingsLanguage.Text("预测就绪 +10 s", "forecast ready +10 s");
      SpectrumView.Set3DTuningDetails(new(rit*(rxCorrection?1-link.DopplerFactor:1),link.XitOffset,forecast)
        { PredictionStatus = status });
    }

    private static IcomScopeForecastTuning CaptureForecastTuning(RadioLink link) =>
      new(link.DownlinkFrequency,link.UplinkFrequency,link.RitEnabled?link.RitOffset:0,link.XitOffset,
        link.DownlinkManualCorrectionEnabled?link.DownlinkManualCorrection:0,
        link.UplinkManualCorrectionEnabled?link.UplinkManualCorrection:0)
      { RxCorrection=link.DownlinkDopplerCorrectionEnabled,TxCorrection=link.UplinkDopplerCorrectionEnabled };
  }
}
