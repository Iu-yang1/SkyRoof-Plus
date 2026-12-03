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
