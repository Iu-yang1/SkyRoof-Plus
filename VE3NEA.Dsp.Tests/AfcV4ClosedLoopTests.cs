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
    public void Ft4CoastHoldsLastForecastRatherThanOldMeasurement()
    {
        var c=new AfcController();
        c.Configure(AfcSignalMode.FT4,AfcControlMode.Auto);
        c.CenterOn(0);
        var ctx=new AfcObservationContext(145000000,1,1000,20,1,false,
            UseRfResidual:true,ModelRfHz:145000000);
        for(int i=0;i<12;i++)
            c.Observe(new(AfcSignalMode.FT4,Epoch.AddMilliseconds(i*200),1,10+4*i,1,.99,true,
                WindowSeconds:.19,TargetTrackId:1),ctx);
        Assert.Equal(AfcTrackingStage.FineTrack,c.Snapshot.Stage);
        var before=c.GetRxCorrectionAt(Epoch.AddSeconds(2.5),.25,false);
        Assert.InRange(before,59,70);
        c.Observe(new(AfcSignalMode.FT4,Epoch.AddSeconds(2.6),1,0,9999,0,false,Ambiguous:true),ctx);
        Assert.Equal(AfcTrackingStage.Coast,c.Snapshot.Stage);
        Assert.Equal(before,c.GetRxCorrectionAt(Epoch.AddSeconds(2.7),.25,false));
        Assert.Equal(before,c.Snapshot.CorrectionHz);
    }

    [Fact]
    public void DelayedFt4MeasurementDoesNotReplaceFutureCommandWithOldEpoch()
    {
        var c=new AfcController();
        c.Configure(AfcSignalMode.FT4,AfcControlMode.Auto);
        c.CenterOn(0);
        var ctx=new AfcObservationContext(145000000,1,1000,20,1,false,
            UseRfResidual:true,ModelRfHz:145000000);
        for(int i=0;i<12;i++)
            c.Observe(new(AfcSignalMode.FT4,Epoch.AddMilliseconds(i*200),1,10+4*i,1,.99,true,
                WindowSeconds:.19,TargetTrackId:1),ctx);
        double before=c.GetRxCorrectionAt(Epoch.AddSeconds(2.5),.25,false);
        // New evidence is valid but older than the epoch of the previous
        // predictive command. It must be compared at the command epoch.
        c.Observe(new(AfcSignalMode.FT4,Epoch.AddSeconds(2.4),1,58,1,.99,true,
            WindowSeconds:.19,TargetTrackId:1,WindowEndUtc:Epoch.AddSeconds(2.6)),ctx);
        Assert.InRange(c.GetRxCorrection(false),before-2,before+2);
    }
}
