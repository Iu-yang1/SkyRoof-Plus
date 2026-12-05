using System;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class AfcV4TrackBankTests
{
    private static readonly DateTime T=new(2026,12,4,0,0,0,DateTimeKind.Utc);
    private static AfcObservation Obs(DateTime utc,double hz,double quality=.9)=>
      new(AfcSignalMode.CW,utc,1,hz,1,quality,true);

    [Fact]
    public void HoldsIdentityAcrossInterferenceAndCatTranslation()
    {
        var bank=new AfcToneTrackBank();
        for(int i=0;i<8;i++)
        {
            var utc=T.AddMilliseconds(i*100);
            var selected=bank.Update(utc,100,true,new[]{Obs(utc,100,.8),Obs(utc,230,.99)});
            Assert.NotNull(selected);
            Assert.Equal(100d,selected!.Value.IfOffsetHz);
        }
        long? id=bank.SelectedId;
        var next=T.AddSeconds(.8);
        Assert.Null(bank.Update(next,100,true,new[]{Obs(next,230,.99)}));
        next=T.AddSeconds(.9);
        var reacquired=bank.Update(next,-200,true,new[]{Obs(next,-200,.8),Obs(next,-70,.99)});
        Assert.NotNull(reacquired);
        Assert.Equal(id,bank.SelectedId);
        Assert.Equal(-200d,reacquired!.Value.IfOffsetHz);
    }

    [Fact]
    public void ReceiverMotionDoesNotFollowWrongPredictedTarget()
    {
        var bank=new AfcToneTrackBank();
        for(int i=0;i<8;i++)
        {
            var utc=T.AddMilliseconds(i*100);
            Assert.NotNull(bank.Update(utc,100,true,new[]{Obs(utc,100),Obs(utc,230)},0));
        }
        long? id=bank.SelectedId;
        var next=T.AddSeconds(.8);
        // The RF predictor is wrong by 130Hz; actual CAT movement is -300Hz.
        var result=bank.Update(next,-70,true,new[]{Obs(next,-200),Obs(next,-70)},-300);
        Assert.NotNull(result);
        Assert.Equal(id,bank.SelectedId);
        Assert.Equal(-200d,result!.Value.IfOffsetHz);
    }

    [Fact]
    public void UnresolvedCrossingRetainsSelectedIdentity()
    {
        var bank=new AfcToneTrackBank();
        for(int i=0;i<15;i++)
        {
            var utc=T.AddMilliseconds(i*100);
            bank.Update(utc,100+i,true,new[]{Obs(utc,100+i),Obs(utc,140-i)},0);
        }
        long? id=bank.SelectedId;
        Assert.NotNull(id);
        var crossing=T.AddSeconds(2);
        Assert.Null(bank.Update(crossing,120,true,new[]{Obs(crossing,120)},0));
        Assert.True(bank.SelectedAmbiguous);
        Assert.Equal(id,bank.SelectedId);
        Assert.True(bank.Count>=2);
    }

    [Fact]
    public void DelayedCrossingApertureRemainsAmbiguousAfterTracksSeparate()
    {
        var bank=new AfcToneTrackBank();
        for(int i=0;i<20;i++)
        {
            double t=i*.1;
            var utc=T.AddSeconds(t);
            bank.Update(utc,100+20*t,true,new[]{Obs(utc,100+20*t),Obs(utc,220-20*t)},0);
        }
        var id=bank.SelectedId;
        Assert.NotNull(id);
        // At the callback the predicted carriers have separated by 40Hz,
        // but the historical FFT aperture contains their crossing.
        var merged=Obs(T.AddSeconds(3),161) with { WindowSeconds=.2 };
        Assert.Null(bank.Update(T.AddSeconds(4),180,true,new[]{merged},0));
        Assert.True(bank.SelectedAmbiguous);
        Assert.Equal(id,bank.SelectedId);
        Assert.Equal(2,bank.Count);
    }

    [Fact]
    public void EstablishedCwTrackCanRefineItsOwnPeakWithStrongerNeighbor()
    {
        var dsp=new AfcSignalProcessing();
        var rng=new Random(83491);
        const int length=9600;
        long id=0;
        int measured=0;
        for(int frame=0;frame<24;frame++)
        {
            var pcm=new float[length];
            for(int i=0;i<pcm.Length;i++)
            {
                double t=(frame*length+i)/48000.0;
                double noise=Math.Sqrt(-2*Math.Log(1-rng.NextDouble()))*Math.Cos(2*Math.PI*rng.NextDouble());
                pcm[i]=(float)(noise+.9*Math.Cos(2*Math.PI*12000*t)+
                    (frame>=10?2.5*Math.Cos(2*Math.PI*12042*t):0));
            }
            var obs=dsp.Analyze(pcm,AfcSignalMode.CW,T.AddSeconds(.2*frame+.1),1,0,
                acquisitionPreset:AfcAcquisitionPreset.Adaptive,predictedIfHz:0,receiverCoordinateHz:0);
            if(!obs.HasAbsoluteReference)continue;
            Assert.InRange(obs.IfOffsetHz,-5,5);
            if(id==0)id=obs.TargetTrackId;
            Assert.Equal(id,obs.TargetTrackId);
            if(frame>=10)measured++;
        }
        Assert.True(id>0);
        Assert.True(measured>0,"Established target must remain observable in the presence of the stronger neighbor.");
    }

    [Theory]
    [InlineData(-300)]
    [InlineData(300)]
    public void InitialSelectionUsesCurrentReceiverCoordinateForOlderStableApertures(int stepHz)
    {
        var bank=new AfcToneTrackBank();
        for(int i=0;i<3;i++)
            Assert.Null(bank.Update(T.AddMilliseconds(i*100),100,true,Array.Empty<AfcObservation>(),0));
        double hint=100+stepHz;
        var sample=T.AddMilliseconds(100);
        var target=Obs(sample,100) with { WindowSeconds=.06 };
        var rival=Obs(sample,hint,.99) with { WindowSeconds=.06 };
        var result=bank.Update(T.AddMilliseconds(400),hint,true,new[]{rival,target},stepHz);
        Assert.NotNull(result);
        Assert.Equal(target.IfOffsetHz,result!.Value.IfOffsetHz);
        Assert.Equal(sample,result.Value.SampleUtc);
        Assert.NotNull(bank.SelectedId);
        Assert.False(bank.SelectedAmbiguous);
    }

    [Fact]
    public void OlderStableApertureIsTranslatedButNotReturnedInNewIfCoordinate()
    {
        var bank=new AfcToneTrackBank();
        for(int i=0;i<8;i++)
        {
            var utc=T.AddMilliseconds(i*100);
            Assert.NotNull(bank.Update(utc,100,true,new[]{Obs(utc,100)},0));
        }
        var id=bank.SelectedId;
        var older=Obs(T.AddMilliseconds(550),100) with { WindowSeconds=.06 };
        var result=bank.Update(T.AddMilliseconds(800),-200,true,new[]{older},-300);
        Assert.NotNull(result);
        Assert.Equal(100d,result!.Value.IfOffsetHz);
        Assert.Equal(older.SampleUtc,result.Value.SampleUtc);
        Assert.Equal(id,bank.SelectedId);
        var mixed=Obs(T.AddMilliseconds(850),-350) with { WindowSeconds=.16 };
        Assert.Null(bank.Update(T.AddMilliseconds(900),-500,true,new[]{mixed},-600));
        Assert.Equal(id,bank.SelectedId);
        var fresh=Obs(T.AddMilliseconds(1000),-500) with { WindowSeconds=.06 };
        Assert.NotNull(bank.Update(T.AddMilliseconds(1000),-500,true,new[]{fresh},-600));
        Assert.Equal(id,bank.SelectedId);
    }
}
