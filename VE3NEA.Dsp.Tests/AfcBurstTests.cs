using System;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;
public sealed class AfcBurstTests
{
    private static readonly DateTime Epoch=new(2026,12,5,0,0,0,DateTimeKind.Utc);
    private const double Nominal=145900000;
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ProvisionalToneOnlyMovesSoftwareAndExpires(int sign)
    {
        var ctrl=new AfcController();
        ctrl.Configure(AfcSignalMode.CW,AfcControlMode.Auto);
        ctrl.CenterOn(0);
        var obs=new AfcObservation(AfcSignalMode.CW,Epoch,1,sign*40,3,.9,false,
            WindowSeconds:.04,WindowEndUtc:Epoch.AddMilliseconds(20),BurstKind:AfcBurstKind.AbsoluteCandidate);
        ctrl.Observe(obs,new AfcObservationContext(Nominal,sign,2000,20,2,false,UseRfResidual:true,ModelRfHz:Nominal));
        Assert.Equal(0d,ctrl.GetRxCorrection(false));
        Assert.Equal(AfcLockState.Acquiring,ctrl.Snapshot.State);
        var tuning=ctrl.SoftwareIfTuningAt(Epoch.AddMilliseconds(30),Nominal,Nominal,0,false);
        Assert.NotNull(tuning);
        Assert.Equal(sign*40d,tuning.GetValueOrDefault().OffsetHz);
        Assert.Equal(sign*10d,ctrl.SoftwareIfTuningAt(Epoch.AddMilliseconds(40),Nominal+30,Nominal,0,false).GetValueOrDefault().OffsetHz);
        Assert.Null(ctrl.SoftwareIfTuningAt(Epoch.AddMilliseconds(50),Nominal,Nominal,0,true));
        Assert.Null(ctrl.SoftwareIfTuningAt(Epoch.AddMilliseconds(250),Nominal,Nominal,0,false));
        var timeline=new AfcSoftwareIfTimeline();
        timeline.Record(tuning.GetValueOrDefault());
        Assert.Null(timeline.At(Epoch.AddMilliseconds(250),AfcSignalMode.CW));
    }

    [Fact]
    public void MixedCatApertureCannotAuthorizeProvisionalNco()
    {
        var ctrl=new AfcController();
        ctrl.Configure(AfcSignalMode.FM,AfcControlMode.Auto);
        ctrl.CenterOn(0);
        var obs=new AfcObservation(AfcSignalMode.FM,Epoch,1,200,10,.9,false,
            WindowSeconds:.08,WindowEndUtc:Epoch.AddMilliseconds(40),BurstKind:AfcBurstKind.AbsoluteCandidate);
        ctrl.Observe(obs,new AfcObservationContext(Nominal,1,2000,20,2,false,
            UseRfResidual:true,ModelRfHz:Nominal,CatUncertaintyHz:300));
        Assert.Equal(0d,ctrl.GetRxCorrection(false));
        Assert.Null(ctrl.SoftwareIfTuningAt(Epoch.AddMilliseconds(50),Nominal,Nominal,0,false));
    }

    [Fact]
    public void NoAbsoluteSpeechCorrectionFromModuloPitch()
    {
        var ctrl=new AfcController();
        ctrl.Configure(AfcSignalMode.SSB,AfcControlMode.Auto);
        ctrl.LockHere();
        var obs=new AfcObservation(AfcSignalMode.SSB,Epoch,1,0,5,.9,false,
            StatisticalOffsetHz:45,StatisticalSigmaHz:5,WindowEndUtc:Epoch.AddMilliseconds(70),
            BurstKind:AfcBurstKind.StatisticalCandidate);
        ctrl.Observe(obs,new AfcObservationContext(Nominal,1,2000,20,2,false,UseRfResidual:true,ModelRfHz:Nominal,AllowSsbRelative:true));
        Assert.Equal(0d,ctrl.GetRxCorrection(false));
        Assert.Null(ctrl.SoftwareIfTuningAt(Epoch.AddMilliseconds(80),Nominal,Nominal,0,false));
    }

    [Fact]
    public void ShortCwWindowProducesProvisionalNotCatReference()
    {
        var dsp=new AfcSignalProcessing();
        var pcm=new float[3600];
        for(int i=0;i<pcm.Length;i++)pcm[i]=(float)(.3*Math.Cos(Math.Tau*12030*i/48000));
        dsp.Analyze(pcm.AsSpan(0,2400),AfcSignalMode.CW,Epoch.AddMilliseconds(25),1,0,
            acquisitionPreset:AfcAcquisitionPreset.Burst);
        var obs=dsp.Analyze(pcm,AfcSignalMode.CW,Epoch.AddMilliseconds(37.5),1,0,acquisitionPreset:AfcAcquisitionPreset.Burst);
        Assert.Equal(AfcBurstKind.AbsoluteCandidate,obs.BurstKind);
        Assert.False(obs.HasAbsoluteReference);
        Assert.InRange(obs.IfOffsetHz,28,32);
    }

    [Theory]
    [InlineData(AfcSignalMode.CW,false)]
    [InlineData(AfcSignalMode.FM,false)]
    [InlineData(AfcSignalMode.SSB,false)]
    [InlineData(AfcSignalMode.SSB,true)]
    public void BurstSchedulingDoesNotWaitForSteadyMinimum(AfcSignalMode mode,bool pilot)
    {
        var profile=AfcTrackingProfile.For(mode,pilot,AfcAcquisitionPreset.Burst);
        Assert.InRange(profile.MinimumSamples,1,2400);
        Assert.InRange(profile.CadenceMilliseconds,25,50);
        var obs=new AfcSignalProcessing().Analyze(new float[2400],mode,Epoch.AddMilliseconds(25),1,
            ssbPilot:pilot,acquisitionPreset:AfcAcquisitionPreset.Burst);
        Assert.Equal(mode==AfcSignalMode.CW?AfcBurstKind.None:AfcBurstKind.NoSignal,obs.BurstKind);
        Assert.False(obs.HasAbsoluteReference);
    }

    [Theory]
    [InlineData(AfcSignalMode.CW,false,1,AfcAcquisitionPreset.Adaptive)]
    [InlineData(AfcSignalMode.CW,false,-1,AfcAcquisitionPreset.Adaptive)]
    [InlineData(AfcSignalMode.FM,false,1,AfcAcquisitionPreset.Adaptive)]
    [InlineData(AfcSignalMode.FM,false,-1,AfcAcquisitionPreset.Adaptive)]
    [InlineData(AfcSignalMode.SSB,true,1,AfcAcquisitionPreset.Adaptive)]
    [InlineData(AfcSignalMode.SSB,true,-1,AfcAcquisitionPreset.Adaptive)]
    [InlineData(AfcSignalMode.SSB,false,1,AfcAcquisitionPreset.Adaptive)]
    [InlineData(AfcSignalMode.SSB,false,-1,AfcAcquisitionPreset.Adaptive)]
    [InlineData(AfcSignalMode.CW,false,1,AfcAcquisitionPreset.Fast)]
    [InlineData(AfcSignalMode.CW,false,-1,AfcAcquisitionPreset.Fast)]
    [InlineData(AfcSignalMode.FM,false,1,AfcAcquisitionPreset.Fast)]
    [InlineData(AfcSignalMode.FM,false,-1,AfcAcquisitionPreset.Fast)]
    [InlineData(AfcSignalMode.SSB,true,1,AfcAcquisitionPreset.Fast)]
    [InlineData(AfcSignalMode.SSB,true,-1,AfcAcquisitionPreset.Fast)]
    [InlineData(AfcSignalMode.SSB,false,1,AfcAcquisitionPreset.Fast)]
    [InlineData(AfcSignalMode.SSB,false,-1,AfcAcquisitionPreset.Fast)]
    [InlineData(AfcSignalMode.CW,false,1,AfcAcquisitionPreset.Sensitive)]
    [InlineData(AfcSignalMode.CW,false,-1,AfcAcquisitionPreset.Sensitive)]
    [InlineData(AfcSignalMode.FM,false,1,AfcAcquisitionPreset.Sensitive)]
    [InlineData(AfcSignalMode.FM,false,-1,AfcAcquisitionPreset.Sensitive)]
    [InlineData(AfcSignalMode.SSB,true,1,AfcAcquisitionPreset.Sensitive)]
    [InlineData(AfcSignalMode.SSB,true,-1,AfcAcquisitionPreset.Sensitive)]
    [InlineData(AfcSignalMode.SSB,false,1,AfcAcquisitionPreset.Sensitive)]
    [InlineData(AfcSignalMode.SSB,false,-1,AfcAcquisitionPreset.Sensitive)]
    public void ConfirmedObservationAndControllerRemainEquivalent(AfcSignalMode mode,bool pilot,int sign,AfcAcquisitionPreset preset)
    {
        const int rate=48000,block=1200;
        var adaptive=new AfcSignalProcessing();
        var burst=new AfcSignalProcessing();
        var baseline=new AfcController();
        var combined=new AfcController();
        baseline.Configure(mode,AfcControlMode.Auto);
        combined.Configure(mode,AfcControlMode.Auto);
        baseline.CenterOn(0);combined.CenterOn(0);
        var profile=AfcTrackingProfile.For(mode,pilot,AfcAcquisitionPreset.Adaptive);
        var fastProfile=AfcTrackingProfile.ForProduction(mode,pilot,preset);
        var pcm=new float[rate*3];
        var hints=new AfcTrackingHintTimeline();
        var random=new Random(1500);
        double phase=0;
        int lastPrecise=-rate,lastFast=-rate,confirmed=0,provisional=0;
        for(int end=block;end<=pcm.Length;end+=block)
        {
            int start=end-block;
            double cat=start>=rate?20:0;
            DateTime startUtc=Epoch.AddSeconds(start/(double)rate);
            hints.Record(new(startUtc,0,-sign*cat));
            for(int i=start;i<end;i++)
            {
                double t=i/(double)rate,hz=sign*(32+3*t-cat);
                if(mode==AfcSignalMode.FM)hz+=1800*Math.Sin(Math.Tau*315*t);
                phase+=Math.Tau*(12000+hz)/rate;
                double value=.4*Math.Cos(phase);
                if(mode==AfcSignalMode.SSB&&!pilot)
                    value=.2*Math.Cos(phase+sign*Math.Tau*400*t)+.15*Math.Cos(phase+sign*Math.Tau*600*t);
                if(mode==AfcSignalMode.CW&&((i/(rate/20))%5==3))value=0;
                if(i>rate&&i<2*rate&&mode==AfcSignalMode.CW)
                    value+=.5*Math.Cos(Math.Tau*(12000+sign*90)*t);
                pcm[i]=(float)(value+.04*(random.NextDouble()-.5));
            }
            int count=Math.Min(end,profile.WindowSamples);
            bool due=count>=profile.MinimumSamples&&end-lastPrecise>=rate*profile.CadenceMilliseconds/1000;
            if(count<fastProfile.MinimumSamples||end-lastFast<rate*fastProfile.CadenceMilliseconds/1000)
            { Assert.False(due);continue; }
            lastFast=end;
            var center=Epoch.AddSeconds((end-count*.5)/rate);
            var frame=pcm.AsSpan(end-count,count);
            var actual=burst.AnalyzeProduction(frame,new(mode,center,1,0,pilot,preset,end,0,-sign*cat,hints));
            var ctx=new AfcObservationContext(Nominal+cat,sign,2000,20,2,false,UseRfResidual:true,
                ModelRfHz:Nominal,AllowSsbRelative:!pilot&&mode==AfcSignalMode.SSB);
            if(due)
            {
                lastPrecise=end;confirmed++;
                var expected=adaptive.Analyze(frame,mode,center,1,0,pilot,AfcAcquisitionPreset.Adaptive,
                    endSample:end,predictedIfHz:0,receiverCoordinateHz:-sign*cat,trackingTimeline:hints);
                Assert.Equal(expected with { SpectrumDb=null,Envelope=null },actual with { SpectrumDb=null,Envelope=null });
                baseline.Observe(expected,ctx);combined.Observe(actual,ctx);
                var epoch=Epoch.AddSeconds(end/(double)rate);
                baseline.Tick(epoch);combined.Tick(epoch);
                Assert.Equal(baseline.GetRxCorrectionAt(epoch,.25,false),combined.GetRxCorrectionAt(epoch,.25,false));
            }
            else
            {
                provisional++;
                Assert.NotEqual(AfcBurstKind.None,actual.BurstKind);
                combined.Observe(actual,ctx);
            }
            Assert.Equal(baseline.Snapshot,combined.Snapshot);
        }
        Assert.True(confirmed>0&&provisional>0);
    }

    [Fact]
    public void FastEndTimestampDoesNotDiscardLaterDeliveredPreciseCenter()
    {
        var a=new AfcController();
        var b=new AfcController();
        a.Configure(AfcSignalMode.FM,AfcControlMode.Auto);
        b.Configure(AfcSignalMode.FM,AfcControlMode.Auto);
        a.CenterOn(0);b.CenterOn(0);
        var ctx=new AfcObservationContext(Nominal,1,2000,20,2,false,UseRfResidual:true,ModelRfHz:Nominal);
        var precise=new AfcObservation(AfcSignalMode.FM,Epoch.AddMilliseconds(150),1,200,10,.95,true,WindowSeconds:.3);
        var fast=new AfcObservation(AfcSignalMode.FM,Epoch.AddMilliseconds(230),1,180,20,.9,false,
            WindowSeconds:.04,WindowEndUtc:Epoch.AddMilliseconds(250),BurstKind:AfcBurstKind.AbsoluteCandidate);
        b.Observe(fast,ctx);
        a.Observe(precise,ctx);b.Observe(precise,ctx);
        Assert.Equal(a.Snapshot,b.Snapshot);
        Assert.Equal(a.GetRxCorrection(false),b.GetRxCorrection(false));
    }
}
