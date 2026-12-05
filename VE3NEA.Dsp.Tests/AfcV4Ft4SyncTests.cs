using System;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class AfcV4Ft4SyncTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void DetectsFirstCostasWithoutWaitingForDecoder(int axis)
    {
        var pcm=new float[16800];
        int[] tones={0,1,3,2};
        double phase=0;
        for(int i=0;i<pcm.Length;i++)
        {
            double t=i/48000.0;
            int symbol=(int)Math.Floor((t-.048)/.048);
            if(symbol<0||symbol>=4) continue;
            phase+=2*Math.PI*(12000+120+axis*tones[symbol]/.048)/48000;
            pcm[i]=(float)(.4*Math.Cos(phase));
        }
        var utc=new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc).AddSeconds(.175);
        var obs=new AfcSignalProcessing().Analyze(pcm,AfcSignalMode.FT4,utc,1,120,
          acquisitionPreset:AfcAcquisitionPreset.Adaptive);
        Assert.True(obs.HasAbsoluteReference);
        Assert.InRange(obs.IfOffsetHz,115,125);
    }

    [Fact]
    public void ConstantToneIsNotCostas()
    {
        var pcm=new float[16800];
        for(int i=0;i<pcm.Length;i++) pcm[i]=(float)(.4*Math.Cos(2*Math.PI*12120*i/48000));
        var utc=new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc).AddSeconds(.175);
        Assert.False(new AfcSignalProcessing().Analyze(pcm,AfcSignalMode.FT4,utc,1,120,
          acquisitionPreset:AfcAcquisitionPreset.Adaptive).HasAbsoluteReference);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void CoherentGroupHasCorrectLaneWithNonzeroCfo(int axis)
    {
        var pcm=new float[24000];
        int[] tones={0,1,3,2};
        double phase=0;
        for(int i=0;i<pcm.Length;i++)
        {
            double t=i/48000.0;
            int symbol=(int)Math.Floor((t-.048)/.048);
            if(symbol<0||symbol>=4)continue;
            phase+=2*Math.PI*(12000+120+axis*tones[symbol]/.048)/48000;
            pcm[i]=(float)(.4*Math.Cos(phase));
        }
        var utc=new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc).AddSeconds(.25);
        var obs=new AfcSignalProcessing().Analyze(pcm,AfcSignalMode.FT4,utc,1,100,
            acquisitionPreset:AfcAcquisitionPreset.Adaptive);
        Assert.True(obs.HasAbsoluteReference);
        Assert.Equal(axis,obs.Ft4Axis);
        Assert.InRange(obs.IfOffsetHz,115,125);
    }

    [Fact]
    public void NoiseHasNoCoherentCostasGroup()
    {
        var rng=new Random(74202);
        var pcm=new float[48000];
        for(int i=0;i<pcm.Length;i++)
            pcm[i]=(float)(Math.Sqrt(-2*Math.Log(1-rng.NextDouble()))*Math.Cos(2*Math.PI*rng.NextDouble()));
        var obs=new AfcSignalProcessing().Analyze(pcm,AfcSignalMode.FT4,
            new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc).AddSeconds(.5),1,0,
            acquisitionPreset:AfcAcquisitionPreset.Adaptive);
        Assert.False(obs.HasAbsoluteReference);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void DistinctGroupsKeepTrackAcrossMeasuredReceiverStep(int axis)
    {
        var dsp=new AfcSignalProcessing();
        var utc=new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc).AddSeconds(.175);
        var a=dsp.Analyze(CostasPcm(new[]{0,1,3,2},axis,120),AfcSignalMode.FT4,
            utc,1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,receiverCoordinateHz:0);
        Assert.True(a.HasAbsoluteReference);
        var next=dsp.Analyze(CostasPcm(new[]{1,0,2,3},axis,40),AfcSignalMode.FT4,
            utc.AddSeconds(1.584),1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,
            predictedIfHz:40,receiverCoordinateHz:-80);
        Assert.True(next.HasAbsoluteReference);
        Assert.Equal(axis,next.Ft4Axis);
        Assert.Equal(a.TargetTrackId,next.TargetTrackId);
        Assert.InRange(next.IfOffsetHz,35,45);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void PayloadCostasLookalikeDoesNotReplaceEstablishedSlot(int axis)
    {
        var dsp=new AfcSignalProcessing();
        var utc=new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc).AddSeconds(.175);
        var first=dsp.Analyze(CostasPcm(new[]{0,1,3,2},axis,120),AfcSignalMode.FT4,
            utc,1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,receiverCoordinateHz:0);
        Assert.True(first.HasAbsoluteReference);
        // The payload may contain the same four tone values. It does not
        // establish a new frame or another independent synchronization group.
        var falseGroup=dsp.Analyze(CostasPcm(new[]{0,1,3,2},axis,145),AfcSignalMode.FT4,
            utc.AddSeconds(.45),1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,receiverCoordinateHz:0);
        Assert.False(falseGroup.HasAbsoluteReference);
        var second=dsp.Analyze(CostasPcm(new[]{1,0,2,3},axis,120),AfcSignalMode.FT4,
            utc.AddSeconds(1.584),1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,receiverCoordinateHz:0);
        Assert.True(second.HasAbsoluteReference);
        Assert.Equal(first.TargetTrackId,second.TargetTrackId);
        Assert.InRange(second.IfOffsetHz,115,125);
    }

    [Theory]
    [InlineData(1,true)]
    [InlineData(-1,true)]
    [InlineData(1,false)]
    [InlineData(-1,false)]
    public void ConfirmedFt4PayloadTracksDesiredLaneNotNeighbor(int axis,bool desired)
    {
        var dsp=new AfcSignalProcessing();
        var utc=new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc).AddSeconds(.175);
        var first=dsp.Analyze(CostasPcm(new[]{0,1,3,2},axis,120),AfcSignalMode.FT4,
            utc,1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,receiverCoordinateHz:0);
        Assert.True(first.HasAbsoluteReference);
        var sync=dsp.Analyze(CostasPcm(new[]{1,0,2,3},axis,120),AfcSignalMode.FT4,
            utc.AddSeconds(1.584),1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,
            predictedIfHz:120,receiverCoordinateHz:0);
        Assert.True(sync.HasAbsoluteReference);
        var pcm=PayloadPcm(axis,desired);
        var center=sync.Ft4FrameUtc.AddSeconds(40*.048+pcm.Length/96000.0);
        var payload=dsp.Analyze(pcm,AfcSignalMode.FT4,center,1,120,
            acquisitionPreset:AfcAcquisitionPreset.Adaptive,predictedIfHz:120,receiverCoordinateHz:0);
        Assert.Equal(desired,payload.HasAbsoluteReference);
        if(desired)
        {
            Assert.Equal(sync.TargetTrackId,payload.TargetTrackId);
            Assert.Equal(axis,payload.Ft4Axis);
            Assert.InRange(payload.IfOffsetHz,127,137);
            Assert.InRange(payload.WindowSeconds,.38,.50);
        }
    }

    private static float[] PayloadPcm(int axis,bool desired)
    {
        int[] tones={1,0,3,2,0,3,1,2,0,3,1,2,3,0};
        const int samplesPerSymbol=2304;
        var pcm=new float[tones.Length*samplesPerSymbol];
        double phase=0,interference=0;
        for(int i=0;i<pcm.Length;i++)
        {
            int j=i/samplesPerSymbol;
            phase+=2*Math.PI*(12132+axis*tones[j]/.048)/48000;
            interference+=2*Math.PI*(12240+axis*tones[(j+1)%tones.Length]/.048)/48000;
            pcm[i]=(float)((desired ? .4*Math.Cos(phase):0)+.8*Math.Cos(interference));
        }
        return pcm;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void NewSlotDoesNotInheritPreviousPayloadClockConfirmation(int axis)
    {
        var dsp=new AfcSignalProcessing();
        var utc=new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc).AddSeconds(.175);
        var a=dsp.Analyze(CostasPcm(new[]{0,1,3,2},axis,120),AfcSignalMode.FT4,
            utc,1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,receiverCoordinateHz:0);
        Assert.True(a.HasAbsoluteReference);
        var confirmed=dsp.Analyze(CostasPcm(new[]{1,0,2,3},axis,120),AfcSignalMode.FT4,
            utc.AddSeconds(1.584),1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,
            predictedIfHz:120,receiverCoordinateHz:0);
        Assert.True(confirmed.HasAbsoluteReference);
        var firstNew=dsp.Analyze(CostasPcm(new[]{0,1,3,2},axis,120),AfcSignalMode.FT4,
            utc.AddSeconds(7.5),1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,
            predictedIfHz:120,receiverCoordinateHz:0);
        Assert.True(firstNew.HasAbsoluteReference);
        var pcm=PayloadPcm(axis,true);
        var center=firstNew.Ft4FrameUtc.AddSeconds(10*.048+pcm.Length/96000.0);
        var payload=dsp.Analyze(pcm,AfcSignalMode.FT4,center,1,120,
            acquisitionPreset:AfcAcquisitionPreset.Adaptive,predictedIfHz:120,receiverCoordinateHz:0);
        Assert.False(payload.HasAbsoluteReference);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void CatTransitionDoesNotCorroborateMixedCostasAperture(int axis)
    {
        var dsp=new AfcSignalProcessing();
        var utc=new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc).AddSeconds(.175);
        var first=dsp.Analyze(CostasPcm(new[]{0,1,3,2},axis,120),AfcSignalMode.FT4,
            utc,1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,receiverCoordinateHz:0);
        Assert.True(first.HasAbsoluteReference);
        dsp.Analyze(new float[16800],AfcSignalMode.FT4,utc.AddSeconds(1.384),1,120,
            acquisitionPreset:AfcAcquisitionPreset.Adaptive,receiverCoordinateHz:0);
        var mixed=dsp.Analyze(CostasPcm(new[]{1,0,2,3},axis,40),AfcSignalMode.FT4,
            utc.AddSeconds(1.584),1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,
            predictedIfHz:40,receiverCoordinateHz:-80);
        Assert.False(mixed.HasAbsoluteReference);
        var third=dsp.Analyze(CostasPcm(new[]{2,3,1,0},axis,40),AfcSignalMode.FT4,
            utc.AddSeconds(3.168),1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive,
            predictedIfHz:40,receiverCoordinateHz:-80);
        Assert.True(third.HasAbsoluteReference);
        Assert.Equal(first.TargetTrackId,third.TargetTrackId);
        Assert.InRange(third.IfOffsetHz,35,45);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void KnownSpectrumAxisRejectsReversedAdjacentCostasAlias(int axis)
    {
        var dsp=new AfcSignalProcessing();
        dsp.SetFt4SpectrumAxis(axis);
        var utc=new DateTime(2026,12,5,0,0,0,DateTimeKind.Utc).AddSeconds(.175);
        var neighbor=CostasPcm(new[]{2,3,1,0},axis,240);
        var absent=dsp.Analyze(neighbor,AfcSignalMode.FT4,utc,1,120,
            acquisitionPreset:AfcAcquisitionPreset.Adaptive);
        Assert.False(absent.HasAbsoluteReference);
        var present=dsp.Analyze(CostasPcm(new[]{0,1,3,2},axis,132),AfcSignalMode.FT4,
            utc.AddSeconds(7.5),1,120,acquisitionPreset:AfcAcquisitionPreset.Adaptive);
        Assert.True(present.HasAbsoluteReference);
        Assert.Equal(axis,present.Ft4Axis);
        Assert.InRange(present.IfOffsetHz,127,137);
    }

    private static float[] CostasPcm(int[] tones,int axis,double hz)
    {
        var pcm=new float[16800];
        double phase=0;
        for(int i=0;i<pcm.Length;i++)
        {
            int symbol=(int)Math.Floor((i/48000.0-.048)/.048);
            if(symbol<0||symbol>=4)continue;
            phase+=2*Math.PI*(12000+hz+axis*tones[symbol]/.048)/48000;
            pcm[i]=(float)(.4*Math.Cos(phase));
        }
        return pcm;
    }
}
