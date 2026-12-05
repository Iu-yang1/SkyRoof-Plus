using System;
using System.ComponentModel;
using System.Linq;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;
public sealed class AfcProductionMigrationTests
{
    private static readonly DateTime Epoch=new(2026,12,5,0,0,0,DateTimeKind.Utc);

    [Theory]
    [InlineData(AfcAcquisitionPreset.Balanced)]
    [InlineData(AfcAcquisitionPreset.Burst)]
    [InlineData(AfcAcquisitionPreset.Adaptive)]
    public void LegacyPresetsMigrateToUnifiedAdaptive(AfcAcquisitionPreset old)
    {
        var settings=new SkyRoof.AfcSettings { AcquisitionPreset=old };
        Assert.Equal(AfcAcquisitionPreset.Adaptive,settings.AcquisitionPreset);
        var converter=TypeDescriptor.GetProperties(settings)[nameof(settings.AcquisitionPreset)]!.Converter;
        Assert.Equal(AfcProductionPresets.Names(),converter.GetStandardValues()!.Cast<AfcAcquisitionPreset>().Select(x=>x.ToString()));
        Assert.Equal(AfcAcquisitionPreset.Adaptive,converter.ConvertFromInvariantString(old.ToString()));
        Assert.Equal(AfcTrackingProfile.ForProduction(AfcSignalMode.CW,false,AfcAcquisitionPreset.Adaptive),
            AfcTrackingProfile.ForProduction(AfcSignalMode.CW,false,old));
    }

    [Fact]
    public void ProvisionalOwnEchoNeverAuthorizesTxCalibration()
    {
        var fast=new AfcObservation(AfcSignalMode.CW,Epoch.AddMilliseconds(80),1,40,2,.95,false,
            WindowSeconds:.04,BurstKind:AfcBurstKind.AbsoluteCandidate);
        Assert.True(AfcTxEchoEvidence.IsFreshTone(fast,Epoch,null));
        Assert.False(AfcTxEchoEvidence.IsConfirmed(fast));
        var precise=fast with { BurstKind=AfcBurstKind.None,HasAbsoluteReference=true };
        Assert.True(AfcTxEchoEvidence.IsFreshTone(precise,Epoch,null));
        Assert.True(AfcTxEchoEvidence.IsConfirmed(precise));
        Assert.False(AfcTxEchoEvidence.IsFreshTone(precise with { WindowSeconds=.2 },Epoch,null));
        Assert.False(AfcTxEchoEvidence.IsFreshTone(precise,Epoch,41));
        Assert.False(AfcTxEchoEvidence.IsFreshTone(precise with { Ambiguous=true },Epoch,null));
    }

    [Fact]
    public void NewCwEchoEstimatorQualifiesSelectedToneAndRejectsPreKeyAperture()
    {
        const int rate=48000;
        var dsp=new AfcSignalProcessing();
        var pcm=new float[rate/2];
        for(int i=0;i<pcm.Length;i++)
        {
            double t=i/(double)rate;
            pcm[i]=(float)((i>=rate/10?.4*Math.Cos(Math.Tau*12040*t):0)
                +.18*Math.Cos(Math.Tau*12340*t));
        }
        AfcObservation? confirmed=null;
        for(int end=2400;end<=pcm.Length;end+=1200)
        {
            var obs=dsp.AnalyzeProduction(pcm.AsSpan(0,end),new(AfcSignalMode.CW,Epoch.AddSeconds(end/(2.0*rate)),
                1,40,true,AfcAcquisitionPreset.Adaptive,end));
            if(AfcTxEchoEvidence.IsFreshTone(obs,Epoch.AddMilliseconds(100),null)&&AfcTxEchoEvidence.IsConfirmed(obs))
                confirmed=obs;
        }
        Assert.NotNull(confirmed);
        Assert.InRange(confirmed.GetValueOrDefault().IfOffsetHz,38,42);
    }

    [Theory]
    [InlineData(AfcAcquisitionPreset.Adaptive)]
    [InlineData(AfcAcquisitionPreset.Fast)]
    [InlineData(AfcAcquisitionPreset.Sensitive)]
    public void DigitalWidebandNeverBecomesProductionAfcReference(AfcAcquisitionPreset preset)
    {
        var pcm=new float[24000];
        for(int i=0;i<pcm.Length;i++)pcm[i]=(float)(.4*Math.Cos(Math.Tau*12040*i/48000));
        var obs=new AfcSignalProcessing().AnalyzeProduction(pcm,new(AfcSignalMode.FT4,Epoch,1,Preset:preset));
        Assert.False(obs.HasAbsoluteReference);
        Assert.Equal(AfcBurstKind.None,obs.BurstKind);
    }
}
