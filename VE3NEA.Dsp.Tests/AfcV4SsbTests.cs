using System;
using Xunit;
using SkyRoof.AFC;

namespace VE3NEA.Dsp.Tests;
public sealed class AfcV4SsbTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpeechHarmonicsDoNotAuthorizeAbsoluteCat(bool moduloConsensus)
    {
        var estimator=new AfcSignalProcessing(ssbModuloConsensus:moduloConsensus);
        var t=new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc);
        var pcm=new float[48000];
        for(int frame=0;frame<2;frame++)
        {
            for(int i=0;i<pcm.Length;i++)
            {
                double v=0;
                for(int h=3;h<=12;h++)
                    v+=Math.Cos(2*Math.PI*(12000+180*h+25+frame*12)*i/48000.0)/h;
                pcm[i]=(float)v;
            }
            var obs=estimator.Analyze(pcm,AfcSignalMode.SSB,t.AddSeconds(frame*.4),1,0,false,AfcAcquisitionPreset.Adaptive);
            Assert.False(obs.HasAbsoluteReference);
            if(frame==1)
            {
                Assert.True(obs.HasRelativeReference);
                Assert.InRange(obs.IfOffsetHz,9,15);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void MatchedHarmonicsSeparatePitchChangeFromRelativeCfo(int axis)
    {
        var estimator=new AfcSignalProcessing(ssbMatchedHarmonics:true);
        var t=new DateTime(2026,12,5,0,0,0,DateTimeKind.Utc);
        var pcm=new float[36000];
        for(int frame=0;frame<2;frame++)
        {
            for(int i=0;i<pcm.Length;i++)
            {
                double v=0;
                for(int h=3;h<=12;h++)
                    v+=Math.Cos(2*Math.PI*(12000+axis*(h*(180+2*frame)+25+12*frame))*i/48000.0)/h;
                pcm[i]=(float)v;
            }
            var obs=estimator.Analyze(pcm,AfcSignalMode.SSB,t.AddSeconds(frame*.25),1,
                acquisitionPreset:AfcAcquisitionPreset.Adaptive,receiverCoordinateHz:0);
            Assert.False(obs.HasAbsoluteReference);
            if(frame==0)Assert.False(obs.HasRelativeReference);
            else
            {
                Assert.True(obs.HasRelativeReference);
                Assert.InRange(obs.IfOffsetHz,axis*12-3,axis*12+3);
                Assert.InRange((obs.SampleUtc-obs.RelativeReferenceUtc).TotalSeconds,.249,.251);
            }
        }
    }
}
