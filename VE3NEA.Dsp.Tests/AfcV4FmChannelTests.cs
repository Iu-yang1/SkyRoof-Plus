using System;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class AfcV4FmChannelTests
{
    [Fact]
    public void SelectedNarrowFmRejectsStrongerSeparatedChannel()
    {
        var pcm = new float[18000];
        const double desired = -2200;
        for (int i = 0; i < pcm.Length; i++)
        {
            double t = i / 48000.0;
            double a = 2*Math.PI*(12000+desired)*t + 1.3*Math.Sin(2*Math.PI*300*t);
            double b = 2*Math.PI*(12000+2900)*t + 1.1*Math.Sin(2*Math.PI*440*t);
            pcm[i] = (float)(.18*Math.Cos(a)+.5*Math.Cos(b));
        }
        var obs = new AfcSignalProcessing().Analyze(pcm,AfcSignalMode.FM,
            new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc),1,desired,
            acquisitionPreset:AfcAcquisitionPreset.Adaptive);
        Assert.True(obs.HasAbsoluteReference);
        Assert.InRange(obs.IfOffsetHz,desired-60,desired+60);
    }

    [Fact]
    public void SelectedFmSpectralFallbackDoesNotQualifyNoise()
    {
        var rng=new Random(73918);
        var pcm=new float[36000];
        for(int i=0;i<pcm.Length;i++)
            pcm[i]=(float)(Math.Sqrt(-2*Math.Log(1-rng.NextDouble()))*Math.Cos(2*Math.PI*rng.NextDouble()));
        var obs=new AfcSignalProcessing().Analyze(pcm,AfcSignalMode.FM,
            new DateTime(2026,12,4,0,0,0,DateTimeKind.Utc),1,-1800,
            acquisitionPreset:AfcAcquisitionPreset.Adaptive);
        Assert.False(obs.HasAbsoluteReference);
    }

    [Theory]
    [InlineData(-420)]
    [InlineData(420)]
    public void SelectedFmCanMeasureLargeInitialResidualWithoutRetuningNeighbor(int residual)
    {
        const double center=-1800;
        var pcm=new float[36000];
        for(int i=0;i<pcm.Length;i++)
        {
            double t=i/48000.0;
            double a=2*Math.PI*(12000+center+residual)*t+1.3*Math.Sin(2*Math.PI*300*t);
            double b=2*Math.PI*(12000+3000)*t+1.1*Math.Sin(2*Math.PI*440*t);
            pcm[i]=(float)(.25*Math.Cos(a)+.4*Math.Cos(b));
        }
        var obs=new AfcSignalProcessing().Analyze(pcm,AfcSignalMode.FM,
            new DateTime(2026,12,5,0,0,0,DateTimeKind.Utc),1,center,
            acquisitionPreset:AfcAcquisitionPreset.Adaptive);
        Assert.True(obs.HasAbsoluteReference);
        Assert.InRange(obs.IfOffsetHz,center+residual-100,center+residual+100);
    }
}
