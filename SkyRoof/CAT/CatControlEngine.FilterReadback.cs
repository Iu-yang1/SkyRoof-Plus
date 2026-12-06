namespace SkyRoof
{
  public partial class CatControlEngine
  {
    private IcomScopeFilterSurvey? filterSurvey;
    private long filterRequestedTicks;
    private bool filterUnsupported;
    internal bool SupportsIcomFilter(IcomRadioProfile profile) =>
      SupportsIcomScopeOutput && RadioCapabilities?.model is string model &&
      (model==profile.Model || (profile.Model=="IC-705" && model=="IC-705-wireless"));
    internal IcomScopeHardwareFilter? RequestIcomFilter(IcomRadioProfile profile)
    {
      if(!SupportsIcomFilter(profile)) return null;
      Interlocked.Exchange(ref filterRequestedTicks,DateTime.UtcNow.Ticks);
      return Volatile.Read(ref filterSurvey)?.Latest;
    }
    internal IcomScopeHardwareFilter? RequestCwReceiveFilter()
    {
      string model=RadioCapabilities?.model??"";
      if(model=="IC-705-wireless")model="IC-705";
      return IcomRadioProfiles.TryGetByModel(model,out var profile)&&profile!=null?RequestIcomFilter(profile):null;
    }
    internal void RefreshHardwareFilter() => Volatile.Read(ref filterSurvey)?.RequestRefresh();
    private void TryReadIcomFilter(bool urgent)
    {
      var now=DateTime.UtcNow;
      if(filterUnsupported || Ptt==true || GetRequestedPtt().HasValue ||
        now.Ticks-Interlocked.Read(ref filterRequestedTicks)>TimeSpan.FromSeconds(2).Ticks ||
        !SupportsIcomScopeOutput) return;
      string model=RadioCapabilities?.model ?? "";
      if(model=="IC-705-wireless") model="IC-705";
      if(!IcomRadioProfiles.TryGetByModel(model,out var profile) || profile==null) return;
      if(urgent && filterSurvey?.Latest?.IsFresh(now)==true) return;
      var survey=filterSurvey;
      if(survey==null) { survey=new(profile); Volatile.Write(ref filterSurvey,survey); }
      if(survey.Next(profile.DefaultCivAddress,now) is not byte[] query) return;
      string? reply=SendReadCommand("U FILTER_READ "+Convert.ToHexString(query.AsSpan(4,query.Length-5)));
      if(reply=="RPRT -11" || reply=="RPRT -1") { filterUnsupported=true; return; }
      IcomScopeFilterSurvey.ObserveSerialReply(survey,reply,DateTime.UtcNow);
    }
  }
}
