using System;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class AfcV4ClosedLoopTests
{
    private static readonly DateTime Epoch = new(2026,12,4,0,0,0,DateTimeKind.Utc);

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void DelayedCatDoesNotAccumulateSameError(int sign)
    {
        var controller = new AfcController();
        controller.Configure(AfcSignalMode.CW,AfcControlMode.Auto);
        controller.CenterOn(0);
        double catBias=0;
        for(int i=0;i<30;i++)
        {
            double model=145000000+15*i;
            if(i>=8) catBias=controller.GetRxCorrection(false);
            double ifHz=sign*(300-catBias);
            var obs=new AfcObservation(AfcSignalMode.CW,Epoch.AddMilliseconds(i*100),1,
                ifHz,1,.99,true,WindowSeconds:.08);
            controller.Observe(obs,new AfcObservationContext(model+catBias,sign,2000,20,1,false,
                UseRfResidual:true,ModelRfHz:model));
            Assert.InRange(controller.GetRxCorrection(false),299,301);
        }
        Assert.Equal(AfcTrackingStage.FineTrack,controller.Snapshot.Stage);
        Assert.InRange(controller.PredictIfAt(Epoch.AddSeconds(3),145000450,145000450), sign*300-1,sign*300+1);
        Assert.InRange(controller.PredictIfAt(Epoch.AddSeconds(3),145000750,145000450),-1,1);
        Assert.InRange(controller.Snapshot.ErrorHz,-1,1);
        controller.Tick(Epoch.AddSeconds(5));
        Assert.Equal(AfcTrackingStage.Coast,controller.Snapshot.Stage);
        controller.Tick(Epoch.AddSeconds(20));
        Assert.Equal(AfcTrackingStage.Reacquire,controller.Snapshot.Stage);
        Assert.InRange(controller.GetRxCorrection(false),299,301);
        controller.Observe(new(AfcSignalMode.CW,Epoch.AddSeconds(21),1,0,1,.99,true),
            new AfcObservationContext(145000300,sign,2000,20,1,false,UseRfResidual:true,ModelRfHz:145000000));
        Assert.Equal(AfcTrackingStage.CoarseLock,controller.Snapshot.Stage);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void WeakFmRfEvidenceSurvivesAlignedCatStepsButNotUnalignedSamples(int sign)
    {
        var c=new AfcController();
        c.Configure(AfcSignalMode.FM,AfcControlMode.Auto);
        c.CenterOn(0);
        const double nominal=145000000;
        void Observe(int ms,double cat,bool aligned=true,bool transmitting=false,double uncertainty=0)
        {
            c.Observe(new(AfcSignalMode.FM,Epoch.AddMilliseconds(ms),1,
                sign*(400-cat),12,.4,true,WindowSeconds:.1),
                new AfcObservationContext(nominal+cat,sign,2000,20,1,transmitting,
                    CatReadbackIsTimeAligned:aligned,UseRfResidual:true,ModelRfHz:nominal,
                    CatUncertaintyHz:uncertainty));
        }
        Observe(0,0);
        Observe(100,150);
        Observe(200,300,false);
        Observe(300,300);
        Observe(400,350);
        Assert.Equal(0d,c.GetRxCorrection(false));
        Observe(500,350,true,true);
        Observe(600,300);
        Observe(700,350);
        Assert.Equal(0d,c.GetRxCorrection(false));
        Observe(800,350,true,false,100);
        Observe(900,0);
        Observe(1000,150);
        Observe(1100,300);
        Observe(1200,350);
        Observe(1300,350);
        Assert.InRange(c.GetRxCorrection(false),399,401);
        Assert.Equal(AfcLockState.Locked,c.Snapshot.State);
    }

    [Fact]
    public void PendingCatStepRaisesMeasurementUncertainty()
    {
        var t=new AfcCatTimeline();
        t.RecordReadback(145000000,Epoch);
        t.RecordRequest(145000100,Epoch.AddMilliseconds(30),AfcCatWriteSource.Afc);
        t.RecordReadback(145000100,Epoch.AddMilliseconds(90));
        Assert.True(t.TryWindowReadback(Epoch.AddMilliseconds(50),.1,out long hz,out double sigma));
        Assert.Equal(145000000L,hz);
        Assert.Equal(100d,sigma);
        Assert.True(t.TryWindowReadback(Epoch.AddMilliseconds(150),.04,out hz,out sigma));
        Assert.Equal(145000100L,hz);
        Assert.Equal(0d,sigma);
    }

    [Fact]
    public void ReadbackAfterApertureRevealsUncertainManualTransition()
    {
        var timeline=new AfcCatTimeline();
        timeline.RecordReadback(145000000,Epoch);
        timeline.RecordReadback(145000300,Epoch.AddMilliseconds(300));
        Assert.True(timeline.TryWindowReadback(Epoch.AddMilliseconds(150),.1,out long hz,out double sigma));
        Assert.Equal(145000000L,hz);
        Assert.Equal(300d,sigma);
        Assert.True(timeline.TryWindowReadback(Epoch.AddMilliseconds(400),.1,out hz,out sigma));
        Assert.Equal(145000300L,hz);
        Assert.Equal(0d,sigma);
    }

    [Fact]
    public void KnownRequestAfterApertureDoesNotInvalidateEarlierSamples()
    {
        var timeline=new AfcCatTimeline();
        timeline.RecordReadback(145000000,Epoch);
        timeline.RecordRequest(145000300,Epoch.AddMilliseconds(250),AfcCatWriteSource.Afc);
        timeline.RecordReadback(145000300,Epoch.AddMilliseconds(300));
        Assert.True(timeline.TryWindowReadback(Epoch.AddMilliseconds(150),.1,out long hz,out double sigma));
        Assert.Equal(145000000L,hz);
        Assert.Equal(0d,sigma);
    }

    [Fact]
    public void LongKeyedApertureIncludesEarlierCatMotion()
    {
        var timeline=new AfcCatTimeline();
        timeline.RecordReadback(145000000,Epoch);
        timeline.RecordReadback(145000300,Epoch.AddMilliseconds(300));
        timeline.RecordReadback(145000300,Epoch.AddSeconds(1.5));
        Assert.True(timeline.TryWindowReadback(Epoch.AddSeconds(1.6),3,out long hz,out double sigma));
        Assert.Equal(145000300L,hz);
        Assert.Equal(300d,sigma);
    }

    [Fact]
    public void InvalidRecentWindowDoesNotBlockOlderButNewValidLongWindow()
    {
        var c=new AfcController();
        c.Configure(AfcSignalMode.CW,AfcControlMode.Auto);
        c.CenterOn(0);
        var ctx=new AfcObservationContext(145000000,1,1000,20,1,false,
            UseRfResidual:true,ModelRfHz:145000000);
        c.Observe(new(AfcSignalMode.CW,Epoch.AddMilliseconds(190),1,0,9999,0,false,
            WindowEndUtc:Epoch.AddMilliseconds(210)),ctx);
        c.Observe(new(AfcSignalMode.CW,Epoch.AddMilliseconds(120),1,50,1,.99,true,
            WindowSeconds:.3,WindowEndUtc:Epoch.AddMilliseconds(270)),ctx);
        Assert.InRange(c.GetRxCorrection(false),49,51);
    }

    [Fact]
    public void ExplicitAmbiguityCoastsImmediatelyButOrdinaryKeyUpDoesNot()
    {
        var c=new AfcController();
        c.Configure(AfcSignalMode.CW,AfcControlMode.Auto);
        c.CenterOn(0);
        var ctx=new AfcObservationContext(145000000,1,1000,20,1,false,
            UseRfResidual:true,ModelRfHz:145000000);
        for(int i=0;i<5;i++)
            c.Observe(new(AfcSignalMode.CW,Epoch.AddMilliseconds(i*100),1,50+i,1,.99,true,
                WindowSeconds:.08,TargetTrackId:1),ctx);
        Assert.Equal(AfcLockState.Locked,c.Snapshot.State);
        c.Observe(new(AfcSignalMode.CW,Epoch.AddMilliseconds(450),1,0,9999,0,false),ctx);
        Assert.Equal(AfcLockState.Locked,c.Snapshot.State);
        double before=c.GetRxCorrection(false);
        c.Observe(new(AfcSignalMode.CW,Epoch.AddMilliseconds(500),1,0,9999,0,false,
            Ambiguous:true),ctx);
        Assert.Equal(AfcTrackingStage.Coast,c.Snapshot.Stage);
        Assert.Equal(AfcLockState.Coasting,c.Snapshot.State);
        Assert.Equal(before,c.GetRxCorrectionAt(Epoch.AddMilliseconds(550),.25,false));
    }

    [Fact]
    public void RetiredFt4ModeCannotAcquireOrMoveSharedReceiveCat()
    {
        var c=new AfcController();
        Assert.Throws<ArgumentOutOfRangeException>(()=>c.Configure(AfcSignalMode.FT4,AfcControlMode.Auto));
        Assert.Throws<ArgumentOutOfRangeException>(()=>AfcTrackingProfile.For(AfcSignalMode.FT4,false));
        var dsp=new AfcSignalProcessing();
        var pcm=new float[48000];
        for(int i=0;i<pcm.Length;i++)
        {
            double t=i/48000.0;
            pcm[i]=(float)(.15*Math.Cos(2*Math.PI*12800*t)+.3*Math.Cos(2*Math.PI*13500*t)+
                .2*Math.Cos(2*Math.PI*14200*t));
        }
        var obs=dsp.Analyze(pcm,AfcSignalMode.FT4,Epoch,1,800,
            acquisitionPreset:AfcAcquisitionPreset.Adaptive);
        Assert.False(obs.HasAbsoluteReference);
        Assert.False(obs.HasRelativeReference);
        var ctx=new AfcObservationContext(145000000,1,1000,20,1,false,
            UseRfResidual:true,ModelRfHz:145000000);
        // Even a stale legacy producer claiming a perfect observation
        // cannot modify a valid analog RX session.
        c.Configure(AfcSignalMode.CW,AfcControlMode.Auto);
        c.CenterOn(0);
        c.Observe(new(AfcSignalMode.CW,Epoch,1,40,1,.99,true),ctx);
        double before=c.GetRxCorrection(false);
        Assert.InRange(before,39,41);
        for(int i=1;i<=6;i++)
            c.Observe(new(AfcSignalMode.FT4,Epoch.AddMilliseconds(i*100),1,800,1,1,true),ctx);
        Assert.Equal(before,c.GetRxCorrection(false));
        Assert.Equal(AfcSignalMode.CW,c.Snapshot.Mode);
    }
}
