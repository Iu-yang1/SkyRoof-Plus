using System;
using System.Linq;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class AfcV4FoundationTests
{
    private static readonly DateTime Epoch = new(2026,12,4,0,0,0,DateTimeKind.Utc);

    [Theory]
    [InlineData(2200)]
    [InlineData(4200)]
    public void ShortSelectedCarrier(int count)
    {
        var pcm=Enumerable.Range(0,count).Select(i=>(float)(
          .25*Math.Cos(2*Math.PI*12137.4*i/48000)+.5*Math.Cos(2*Math.PI*12580*i/48000))).ToArray();
        var obs=new AfcSignalProcessing().Analyze(pcm,AfcSignalMode.CW,Epoch,1,137,
          acquisitionPreset:AfcAcquisitionPreset.Adaptive);
        Assert.True(obs.HasAbsoluteReference);
        Assert.InRange(obs.IfOffsetHz,134,141);
    }

    [Fact]
    public void StreamingOverlapsMatchIndependentCwWindows()
    {
        var pcm=Enumerable.Range(0,16000).Select(i=>(float)(.4*Math.Cos(2*Math.PI*12137.4*i/48000))).ToArray();
        var stream=new AfcSignalProcessing();
        for (int end=4000;end<=16000;end+=2400)
        {
            int n=Math.Min(end,8000);
            var window=pcm.AsSpan(end-n,n);
            var time=Epoch.AddSeconds((end-n/2.0)/48000);
            var a=stream.Analyze(window,AfcSignalMode.CW,time,1,137,
              acquisitionPreset:AfcAcquisitionPreset.Adaptive,endSample:end);
            var b=new AfcSignalProcessing().Analyze(window,AfcSignalMode.CW,time,1,137,
              acquisitionPreset:AfcAcquisitionPreset.Adaptive);
            Assert.True(a.HasAbsoluteReference);
            Assert.InRange(a.IfOffsetHz-b.IfOffsetHz,-.15,.15);
        }
        var reset=stream.Analyze(pcm.AsSpan(0,4000),AfcSignalMode.CW,Epoch.AddSeconds(1),2,137,
          acquisitionPreset:AfcAcquisitionPreset.Adaptive,endSample:4000);
        Assert.True(reset.HasAbsoluteReference);
    }

    [Fact]
    public void TxLegacyProfileUnchanged()
    {
        Assert.Equal(12000,AfcTrackingProfile.For(AfcSignalMode.CW,true,AfcAcquisitionPreset.Adaptive,true).MinimumSamples);
        Assert.False(new AfcSignalProcessing().Analyze(new float[4200],AfcSignalMode.CW,Epoch,1,0,true,
          AfcAcquisitionPreset.Adaptive,legacyTone:true).HasAbsoluteReference);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ResidualInvariantToCatAndOrbit(int sign)
    {
        double first=AfcResidualKalman.ResidualHz(145000000,70*sign,0,sign,145000000);
        double second=AfcResidualKalman.ResidualHz(145000150,-60*sign,0,sign,145000020);
        Assert.Equal(70d,first);
        Assert.Equal(first,second);
    }

    [Fact]
    public void KalmanConvergesAndRejectsOutlier()
    {
        var k=new AfcResidualKalman();
        for(int i=0;i<40;i++) Assert.True(k.Update(Epoch.AddMilliseconds(i*100),50+.3*i,2,.5));
        var s=k.Estimate!.Value;
        Assert.InRange(s.RateHzPerSecond,2.5,3.5);
        Assert.InRange(s.FrequencyHz,61.2,62.2);
        Assert.True(s.FrequencyVariance*s.RateVariance>=s.CrossCovariance*s.CrossCovariance-1e-9);
        Assert.False(k.Update(s.Utc,500,1));
        Assert.False(k.Update(s.Utc.AddMilliseconds(100),500,1));
        Assert.Equal(s,k.Estimate!.Value);
        Assert.True(k.Predict(s.Utc.AddSeconds(2))!.Value.FrequencyVariance>s.FrequencyVariance);
    }

    [Fact]
    public void OverlapRetainsUncertainty()
    {
        var a=new AfcResidualKalman(); var b=new AfcResidualKalman();
        a.Update(Epoch,0,5); b.Update(Epoch,0,5);
        a.Update(Epoch.AddMilliseconds(100),1,5);
        b.Update(Epoch.AddMilliseconds(100),1,5,.1);
        Assert.True(b.Estimate!.Value.FrequencyVariance>a.Estimate!.Value.FrequencyVariance);
    }

    [Fact]
    public void DelayedAperturesEstimateFrequencyAtAssociationEpoch()
    {
        var k=new AfcResidualKalman(9,15);
        for(int i=1;i<=80;i++)
        {
            double t=i*.05,lag=Math.Min(t,i%3==0?.30:.03);
            Assert.True(k.Update(Epoch.AddSeconds(t),50+20*(t-lag),1.5,.5,25,
                measurementLagSeconds:lag));
            var s=k.Estimate!.Value;
            Assert.True(s.FrequencyVariance*s.RateVariance>=s.CrossCovariance*s.CrossCovariance-1e-9);
            if(i>=20)
            {
                Assert.InRange(s.FrequencyHz,50+20*t-1,50+20*t+1);
                Assert.InRange(s.RateHzPerSecond,18,22);
            }
        }
    }
}
