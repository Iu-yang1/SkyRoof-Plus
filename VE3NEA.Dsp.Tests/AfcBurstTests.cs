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
        var pcm=new float[2400];
        for(int i=0;i<pcm.Length;i++)pcm[i]=(float)(.3*Math.Cos(Math.Tau*12030*i/48000));
        var obs=dsp.Analyze(pcm,AfcSignalMode.CW,Epoch.AddMilliseconds(25),1,0,acquisitionPreset:AfcAcquisitionPreset.Burst);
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
        Assert.Equal(AfcBurstKind.NoSignal,obs.BurstKind);
        Assert.False(obs.HasAbsoluteReference);
    }
}
