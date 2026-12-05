using System;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class AfcV4SsbDifferentialTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void RelativeCoordinateCancelsCatStepsAndHoldsAcrossGap(int sign)
    {
        var c=new AfcController();
        c.Configure(AfcSignalMode.SSB,AfcControlMode.Auto);
        c.LockHere();
        DateTime epoch=new(2026,12,4,0,0,0,DateTimeKind.Utc);
        const double model=145900000;
        double cat=0,previous=0;
        for(int i=0;i<12;i++)
        {
            var utc=epoch.AddMilliseconds(i*250);
            if(i==8)cat=20;
            double delta=sign*(i==8? -20: i<8&&i>0?3:0);
            var obs=new AfcObservation(AfcSignalMode.SSB,utc,1,delta,3,.99,false,
                WindowSeconds:.25,HasRelativeReference:i>0,
                RelativeReferenceUtc:i>0?utc.AddMilliseconds(-250):default);
            c.Observe(obs,new AfcObservationContext(model+cat,sign,2000,20,1,false,
                UseRfResidual:true,ModelRfHz:model,AllowSsbRelative:true));
            if(i==7)previous=c.GetRxCorrection(false);
        }
        Assert.InRange(previous,8,26);
        Assert.InRange(c.GetRxCorrection(false),previous-7,previous+7);
        double held=c.GetRxCorrection(false);
        c.Observe(new(AfcSignalMode.SSB,epoch.AddSeconds(5),1,0,9999,0,false),
            new AfcObservationContext(model+cat,sign,2000,20,1,false,
                UseRfResidual:true,ModelRfHz:model,AllowSsbRelative:true));
        Assert.Equal(held,c.GetRxCorrection(false));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ExplicitEarlierSpeechReferenceBridgesMissingFitWithoutIntegratingSilence(int sign)
    {
        var c=new AfcController();
        c.Configure(AfcSignalMode.SSB,AfcControlMode.Auto);
        c.LockHere();
        var epoch=new DateTime(2026,12,5,0,0,0,DateTimeKind.Utc);
        var ctx=new AfcObservationContext(145900000,sign,2000,20,1,false,
            UseRfResidual:true,ModelRfHz:145900000,AllowSsbRelative:true);
        c.Observe(new(AfcSignalMode.SSB,epoch,1,0,9999,0,false),ctx);
        var first=epoch.AddMilliseconds(125);
        c.Observe(new(AfcSignalMode.SSB,first,1,sign*3,3,.9,false,
            WindowSeconds:.125,HasRelativeReference:true,RelativeReferenceUtc:epoch),ctx);
        c.Observe(new(AfcSignalMode.SSB,epoch.AddMilliseconds(250),1,0,9999,0,false),ctx);
        Assert.Equal(AfcTrackingStage.Coast,c.Snapshot.Stage);
        c.Observe(new(AfcSignalMode.SSB,epoch.AddMilliseconds(375),1,sign*6,3,.9,false,
            WindowSeconds:.125,HasRelativeReference:true,RelativeReferenceUtc:first),ctx);
        Assert.Equal(AfcLockState.Locked,c.Snapshot.State);
        double held=c.GetRxCorrection(false);
        Assert.InRange(held,1,10);
        c.Observe(new(AfcSignalMode.SSB,epoch.AddSeconds(2),1,0,9999,0,false),ctx);
        Assert.Equal(held,c.GetRxCorrection(false));
    }
}
