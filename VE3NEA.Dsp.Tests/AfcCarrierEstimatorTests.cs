using System;
using System.Numerics;
using SkyRoof.AFC;
using Xunit;

namespace VE3NEA.Dsp.Tests;
public sealed class AfcCarrierEstimatorTests
{
    [Theory]
    [InlineData(6.27)]
    [InlineData(-6.27)]
    public void RectangularQuinnAndKayRecoverKnownComplexTone(double hz)
    {
        const int n=500,rate=1000;
        var pcm=new Complex[n];
        for(int i=0;i<n;i++)pcm[i]=Complex.FromPolarCoordinates(1,Math.Tau*hz*i/rate);
        int peak=(int)Math.Round(hz*n/rate);
        Complex Dft(int k)
        {
            Complex sum=Complex.Zero;
            for(int i=0;i<n;i++)sum+=pcm[i]*Complex.FromPolarCoordinates(1,-Math.Tau*k*i/n);
            return sum;
        }
        double estimate=(peak+AfcCarrierEstimators.QuinnSecond(Dft(peak-1),Dft(peak),Dft(peak+1)))*rate/n;
        Assert.InRange(estimate,hz-.001,hz+.001);
        Assert.InRange(AfcCarrierEstimators.Kay(pcm,rate),hz-1e-8,hz+1e-8);
        var prompts=new Complex[25];
        for(int i=0;i<prompts.Length;i++)prompts[i]=Complex.FromPolarCoordinates(10,Math.Tau*hz*i/50);
        Assert.InRange(AfcCarrierEstimators.FllPll(prompts,50,3),hz-1e-8,hz+1e-8);
        Assert.True(double.IsNaN(AfcCarrierEstimators.FllPll(new Complex[25],50,3)));
    }

    [Fact]
    public void TimeAlignedEnvelopePrefersSameKeyingNotAbsolutePower()
    {
        var utc=new DateTime(2026,12,5,0,0,0,DateTimeKind.Utc);
        var a=new AfcCwEnvelope(utc,.02,new double[]{0,0,3,3,3,0,0,2,2,0,0,3,3,0});
        var b=new AfcCwEnvelope(utc,.02,new double[]{5,5,8,8,8,5,5,7,7,5,5,8,8,5});
        var c=new AfcCwEnvelope(utc,.02,new double[]{3,3,0,0,0,3,3,0,0,3,3,0,0,3});
        Assert.InRange(a.Distance(b),0,1e-8);
        Assert.True(a.Distance(c)>3);
    }
}
