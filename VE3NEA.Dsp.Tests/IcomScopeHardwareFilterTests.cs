using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;
public sealed class IcomScopeHardwareFilterTests
{
  [Theory]
  [InlineData(0x09,500)]
  [InlineData(0x10,600)]
  [InlineData(0x28,2400)]
  [InlineData(0x40,3600)]
  [InlineData(0xFA,0)]
  public void WidthUsesPackedBcd(byte code,int expected) =>
    Assert.Equal(expected,IcomScopeHardwareFilter.DecodeWidth(1,2,code));

  [Theory]
  [InlineData("IC-9700",0xA2,437808350L)]
  [InlineData("IC-705",0xA4,144300000L)]
  [InlineData("IC-905",0xAC,10368000000L)]
  public void SimulatedSurveyUsesCorrectModelAndReadOnlyQueries(string model,byte address,long hz)
  {
    Assert.True(IcomRadioProfiles.TryGetByModel(model,out var profile));
    var survey=new IcomScopeFilterSurvey(profile!);
    var now=DateTime.UnixEpoch;
    int count=profile!.MayUseMainSubScope?13:11;
    for(int i=0;i<count;i++)
    {
      var q=survey.Next(address,now)!;
      Assert.NotNull(q);
      byte[] data=q[4] switch
      {
        7=>[1],4=>[1,2],0x1A when q[5]==6=>[0,0],
        0x1A when q[5]==5=>[1],0x1A=>[0x28],0x14=>[0x01,0x28],
        0x27=>[q[5]==0x1C?(byte)2:(byte)1],
        3=>Frequency(hz),_=>throw new InvalidOperationException()
      };
      if(q[4]==7) Assert.True(profile.MayUseMainSubScope);
      byte[] reply=[0xFE,0xFE,0xE0,address,..q[4..^1],..data,0xFD];
      survey.Observe(reply,address,now.AddMilliseconds(5));
      now=now.AddMilliseconds(100);
    }
    var result=Assert.IsType<IcomScopeHardwareFilter>(survey.Latest);
    Assert.Equal(hz,result.DialHz);
    Assert.Equal(2400,result.WidthHz);
    Assert.Equal((byte)2,result.CenterType);
    Assert.NotNull(result.MarkerType);
    Assert.Equal(profile.MayUseMainSubScope?1:0,result.Scope);
    Assert.True(result.TryBand(0,out var band));
    Assert.Equal(hz+300,band.LowerHz);
    Assert.Equal(hz+2700,band.UpperHz);
    Assert.False(result.IsFresh(now.AddSeconds(5)));
  }

  [Theory]
  [InlineData(1,128,128,300,2700)]
  [InlineData(0,128,128,-2700,-300)]
  [InlineData(1,64,192,900,2100)]
  [InlineData(0,64,192,-2100,-900)]
  [InlineData(1,192,192,900,3300)]
  public void ModeledTwinPbtIntersection(byte mode,int pbt1,int pbt2,int low,int high)
  {
    const long hz=437808350;
    var filter=new IcomScopeHardwareFilter(0,hz,mode,2,false,2400)
      { Pbt1=pbt1,Pbt2=pbt2,CapturedUtc=DateTime.UnixEpoch };
    Assert.True(filter.TryBand(0,out var band));
    Assert.Equal(hz+low,band.LowerHz);
    Assert.Equal(hz+high,band.UpperHz);
  }

  [Fact]
  public void SurveyRejectsReceiverChangeAndModeChange()
  {
    foreach(bool changeReceiver in new[]{true,false})
    {
      var survey=new IcomScopeFilterSurvey(IcomRadioProfiles.Ic9700);
      var now=DateTime.UnixEpoch;
      for(int i=0;i<13;i++)
      {
        byte[] q=survey.Next(0xA2,now)!;
        byte[] data=q[4] switch
        {
          7=>[i==12 && changeReceiver?(byte)1:(byte)0],
          4=>[i==8 && !changeReceiver?(byte)0:(byte)1,2],
          0x1A when q[5]==6=>[0,0],0x1A=>[0x28],
          0x14=>[0x01,0x28],0x27=>[0],
          3=>Frequency(437808350),_=>throw new InvalidOperationException()
        };
        survey.Observe([0xFE,0xFE,0xE0,0xA2,..q[4..^1],..data,0xFD],0xA2,now.AddMilliseconds(5));
        now=now.AddMilliseconds(100);
      }
      Assert.Null(survey.Latest);
    }
  }

  [Theory]
  [InlineData("IC-9700",0xA2)]
  [InlineData("IC-705",0xA4)]
  [InlineData("IC-905",0xAC)]
  public void StableModeCachesWidthAcrossTimeoutsAndRefreshesOnChange(string model,byte address)
  {
    Assert.True(IcomRadioProfiles.TryGetByModel(model,out var profile));
    var survey=new IcomScopeFilterSurvey(profile!);
    var now=DateTime.UnixEpoch;
    int widthReads=0;
    byte mode=1,fil=2,scope=0,dataMode=0;
    long dial=437808350;
    bool omitMode=false;
    void Poll(int count)
    {
      for(int i=0;i<count;i++,now=now.AddMilliseconds(100))
      {
        byte[]? q=survey.Next(address,now);
        if(q==null) continue;
        if(q[4]==4 && omitMode) continue;
        byte[] data=q[4] switch
        {
          7=>[scope],4=>[mode,fil],0x1A when q[5]==6=>[dataMode,fil],
          0x1A when q[5]==5=>[1],0x1A=>[0x28],0x14=>[0x01,0x28],
          0x27=>[q[5]==0x1C?(byte)2:(byte)1],3=>Frequency(dial),
          _=>throw new InvalidOperationException()
        };
        if(q[4]==0x1A && q[5]==3) widthReads++;
        survey.Observe([0xFE,0xFE,0xE0,address,..q[4..^1],..data,0xFD],address,now.AddMilliseconds(5));
      }
    }
    Poll(100);
    Assert.Equal(1,widthReads);
    Assert.Equal(2400,survey.Latest?.WidthHz);
    var captured=survey.Latest?.CapturedUtc;
    dial+=5000;
    Poll(300);
    Assert.Equal(1,widthReads);
    Assert.Equal(dial,survey.Latest?.DialHz);
    Assert.Equal(captured,survey.Latest?.CapturedUtc);
    omitMode=true;
    Poll(100);
    Assert.Equal(1,widthReads);
    Assert.Equal(2400,survey.Latest?.WidthHz);
    omitMode=false; mode=0;
    Poll(100);
    Assert.Equal(2,widthReads);
    Assert.Equal((byte)0,survey.Latest?.Mode);
    fil=1;
    Poll(100);
    Assert.Equal(3,widthReads);
    dataMode=1;
    Poll(100);
    Assert.Equal(4,widthReads);
    Assert.True(survey.Latest?.Data==true);
    if(profile!.MayUseMainSubScope)
    {
      scope=1;
      Poll(100);
      Assert.Equal(5,widthReads);
      Assert.Equal((byte)1,survey.Latest?.Scope);
    }
    int before=widthReads;
    survey.RequestRefresh();
    Poll(100);
    Assert.Equal(before+1,widthReads);
    Assert.Equal(2400,survey.Latest?.WidthHz);
  }

  private static byte[] Frequency(long hz)
  {
    Assert.True(IcomCivFrequencyCodec.TryEncode(hz,hz>=10000000000L?6:5,out var encoded));
    return encoded;
  }

  [Fact]
  public void WrongAddressAndMissingRepliesNeverPublish()
  {
    var survey=new IcomScopeFilterSurvey(IcomRadioProfiles.Ic9700);
    var t=DateTime.UnixEpoch;
    Assert.NotNull(survey.Next(0xA2,t));
    survey.Observe([0xFE,0xFE,0xE0,0xA4,7,0xD2,0,0xFD],0xA2,t.AddMilliseconds(1));
    Assert.Null(survey.Next(0xA2,t.AddMilliseconds(100)));
    for(int i=1;i<30;i++) survey.Next(0xA2,t.AddMilliseconds(i*500));
    Assert.Null(survey.Latest);
  }
}
