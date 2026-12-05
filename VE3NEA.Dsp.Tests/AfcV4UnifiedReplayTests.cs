using System;
using NAudio.Wave;
using Google.Protobuf;
using SkyRoof.AFC;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.Station;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class AfcV4UnifiedReplayTests
{
    private static readonly DateTime Epoch=new(2026,12,4,0,0,0,DateTimeKind.Utc);
    private const long Nominal=145900000;
    private const int Rate=48000;

    [Theory]
    [InlineData(AfcSignalMode.CW,1)]
    [InlineData(AfcSignalMode.CW,-1)]
    [InlineData(AfcSignalMode.FM,1)]
    [InlineData(AfcSignalMode.SSB,-1)]
    public void DesktopAndStationReceiveIdenticalReplay(AfcSignalMode mode,int sign)
    {
        var desktop=new AfcController();
        desktop.Configure(mode,AfcControlMode.Auto);
        desktop.CenterOn(0);
        var remote=new StationAfcSession(new AfcOpenRequest
        {
            JobId="replay",Mode=mode.ToString(),Control="Auto",Sign=sign,
            MaxCorrectionHz=2000,FmDeadbandHz=20,ToneDeadbandHz=1,CenterHz=0,
            SsbRelative=mode==AfcSignalMode.SSB
        });
        var desktopRing=new AfcPcmRing();
        var stationRing=new StationIfSamples();
        var dDsp=new AfcSignalProcessing();
        var sDsp=new AfcSignalProcessing();
        var profile=AfcTrackingProfile.For(mode,false,AfcAcquisitionPreset.Adaptive);
        var format=WaveFormat.CreateIeeeFloatWaveFormat(Rate,1);
        int block=Rate*profile.CadenceMilliseconds/1000;
        int nBlocks=(int)Math.Ceiling(3.0*Rate/block);
        var timeline=new AfcCatTimeline();
        bool found=false;
        for(int b=0;b<nBlocks;b++)
        {
            var pcm=MakeBlock(b,block,mode,sign);
            var bytes=new byte[pcm.Length*sizeof(float)];
            Buffer.BlockCopy(pcm,0,bytes,0,bytes.Length);
            var utc=Epoch.AddSeconds((b+1)*block/(double)Rate);
            timeline.RecordReadback(Nominal,utc.AddSeconds(-block/(double)Rate));
            remote.Readback(new TrackingSnapshot
            {
                CatApplied=true,CatReadbackUtcMilliseconds=new DateTimeOffset(utc.AddSeconds(-block/(double)Rate)).ToUnixTimeMilliseconds(),
                ActualRxHz=Nominal,RxHz=Nominal,SupportsDuplexFrequencies=true,
                ActualRxMode=sign>0?"USB":"LSB"
            });
            desktopRing.Append(pcm);
            stationRing.Accept(bytes,format,0,utc);
            var station=stationRing.Take(profile,utc.AddMilliseconds(1));
            if(station is not { } frame)continue;
            var samples=desktopRing.Copy(0,Math.Min(desktopRing.Used,profile.WindowSamples));
            Assert.Equal(samples,frame.Pcm);
            var center=utc.AddSeconds(-samples.Length/(2.0*Rate));
            Assert.InRange(Math.Abs((center-frame.Utc).TotalMilliseconds),0,1);
            var d=dDsp.Analyze(samples,mode,center,frame.Generation,0,
                acquisitionPreset:AfcAcquisitionPreset.Adaptive,endSample:frame.EndSample);
            var r=sDsp.Analyze(frame.Pcm,mode,frame.Utc,frame.Generation,0,
                acquisitionPreset:AfcAcquisitionPreset.Adaptive,endSample:frame.EndSample);
            Assert.Equal(d.HasAbsoluteReference,r.HasAbsoluteReference);
            Assert.Equal(d.HasRelativeReference,r.HasRelativeReference);
            Assert.InRange(Math.Abs(d.IfOffsetHz-r.IfOffsetHz),0,.01);
            found|=d.HasAbsoluteReference||d.HasRelativeReference;
            var wire=AfcMeasurement.Parser.ParseFrom(AfcMeasurementCodec.Encode(r).ToByteArray());
            var decoded=AfcMeasurementCodec.Decode(mode,wire);
            Assert.Equal(r.TargetTrackId,decoded.TargetTrackId);
            // Compare at identical millisecond wire epochs and actual RF
            // readback support; the unquantized DSP parity is checked above.
            bool aligned=timeline.TryWindowReadback(decoded.SampleUtc,decoded.WindowSeconds,out long rf,out double uncertainty);
            desktop.Observe(decoded,new AfcObservationContext(rf,sign,2000,20,1,false,
                CatReadbackIsTimeAligned:aligned,CalibrationInProgress:!aligned,
                NominalSign:sign,UseRfResidual:true,ModelRfHz:Nominal,CatUncertaintyHz:uncertainty,
                AllowSsbRelative:mode==AfcSignalMode.SSB));
            desktop.Tick(utc);
            var status=remote.Update(wire,null,utc,Nominal);
            Assert.Equal(desktop.Snapshot.State.ToString(),status.State);
            Assert.Equal(desktop.Snapshot.Stage.ToString(),status.Stage);
            Assert.InRange(Math.Abs(desktop.GetRxCorrection(false)-status.CorrectionHz),0,1e-8);
        }
        Assert.True(found);
    }

    private static float[] MakeBlock(int index,int count,AfcSignalMode mode,int sign)
    {
        var pcm=new float[count];
        for(int i=0;i<count;i++)
        {
            double t=(index*count+i)/(double)Rate;
            double phase=2*Math.PI*(12000+sign*25)*t;
            if(mode==AfcSignalMode.FM)phase+=1.3*Math.Sin(2*Math.PI*300*t);
            if(mode==AfcSignalMode.SSB)
            {
                double v=0;
                for(int h=3;h<=12;h++)v+=Math.Cos(phase+2*Math.PI*sign*180*h*t)/h;
                pcm[i]=(float)(.3*v);
            }
            else pcm[i]=(float)(.3*Math.Cos(phase));
        }
        return pcm;
    }

    [Fact]
    public void SharedRingRejectsGapAndPreservesWrappedTail()
    {
        var ring=new AfcPcmRing(8);
        ring.Append(new float[]{0,1,2,3,4,5,6,7,8,9});
        Assert.Equal(new float[]{4,5,6,7},ring.Copy(2,4));
        var now=AfcPcmRing.NormalizePacketUtc(Epoch,Epoch,Epoch,1600,out bool gap);
        Assert.False(gap);
        Assert.Equal(Epoch.AddSeconds(1600/48000.0),now);
        AfcPcmRing.NormalizePacketUtc(Epoch.AddSeconds(1),now,Epoch,1600,out gap);
        Assert.True(gap);
        ring.Clear();
        Assert.Equal(0,ring.Used);
        Assert.Throws<ArgumentOutOfRangeException>(()=>ring.Copy(0,1));
    }

    [Fact]
    public void HintTimelineUsesOnlySampleEpochOrEarlier()
    {
        var hints=new AfcTrackingHintTimeline();
        hints.Record(new(Epoch.AddMilliseconds(200),-200,-300));
        hints.Record(new(Epoch,100,0));
        Assert.Equal(100d,hints.At(Epoch.AddMilliseconds(199)).PredictedIfHz);
        Assert.Equal(-300d,hints.At(Epoch.AddMilliseconds(201)).ReceiverCoordinateHz);
        Assert.True(double.IsNaN(hints.At(Epoch.AddMilliseconds(-1)).ReceiverCoordinateHz));
        Assert.True(double.IsNaN(hints.At(Epoch.AddSeconds(2)).ReceiverCoordinateHz));
        hints.Clear();
        Assert.True(double.IsNaN(hints.At(Epoch).PredictedIfHz));
    }

    [Fact]
    public void CoordinateRampDoesNotLookLikeCatStepAndFutureReadDoesNotRewriteHistory()
    {
        var hints=new AfcTrackingHintTimeline();
        hints.Record(new(Epoch,100,0,50,53));
        hints.Record(new(Epoch.AddMilliseconds(200),110.6,10,50,53));
        Assert.Equal(5d,hints.At(Epoch.AddMilliseconds(100)).ReceiverCoordinateHz,8);
        Assert.True(hints.TryTranslate(Epoch.AddMilliseconds(100),.10,1,
            Epoch.AddMilliseconds(250),12.5,out var stable));
        Assert.Equal(7.5,stable!.Value,8);
        hints.Record(new(Epoch.AddMilliseconds(400),-180,-280,50,53));
        Assert.True(hints.TryTranslate(Epoch.AddMilliseconds(300),.1,1,
            Epoch.AddMilliseconds(450),-277.5,out var mixed));
        Assert.Null(mixed);
        Assert.Equal(15d,hints.At(Epoch.AddMilliseconds(300)).ReceiverCoordinateHz,8);
    }

    [Theory]
    [InlineData(480,480,true)]
    [InlineData(480,960,false)]
    [InlineData(480,0,false)]
    [InlineData(-1,480,true)]
    [InlineData(480,-1,true)]
    public void ExplicitIfSampleIndexDetectsShortGaps(long expected,long actual,bool continuous)
    {
        Assert.Equal(continuous,AfcPcmRing.FramesContinuous(expected,actual));
    }

    [Theory]
    [InlineData("FT4","Auto")]
    [InlineData("FT4","Assist")]
    [InlineData("3","Auto")]
    public void StationRejectsRetiredDigitalRxAfcProfile(string mode,string control)
    {
        Assert.Throws<ArgumentException>(()=>new StationAfcSession(new AfcOpenRequest
        {
            JobId="digital",Mode=mode,Control=control,Sign=1,
            MaxCorrectionHz=2000,FmDeadbandHz=20,ToneDeadbandHz=1
        }));
    }
}
