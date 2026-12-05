using System;
using System.Numerics;
using SkyRoof.AFC;
using SkyRoof.IF;
using Xunit;

namespace VE3NEA.Dsp.Tests;
public sealed class AfcSoftwareIfTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ActualCatReadbackTransfersCorrectionWithoutDoubleCompensation(int sign)
    {
        const double model=145000000,truth=400;
        foreach(double applied in new[]{0,150,300,400})
        {
            double ifHz=sign*(truth-applied);
            double software=AfcSoftwareIfTuning.RemainingHz(sign,truth,model+applied,model);
            Assert.Equal(0d,ifHz-software);
        }
    }

    [Fact]
    public void NcoFrequencyChangesRetainPhase()
    {
        var nco=new AfcComplexNco(48000);
        nco.SetFrequency(120);
        for(int i=0;i<321;i++)nco.Next();
        nco.SetFrequency(-85);
        Assert.InRange(Complex.Abs(nco.Next()-Complex.FromPolarCoordinates(1,-Math.Tau*120*321/48000)),0,1e-10);
    }

    [Theory]
    [InlineData(IfAfMode.Usb,1)]
    [InlineData(IfAfMode.Lsb,-1)]
    public void PrefilterNcoRestoresToneOutsideUncorrectedSoftwarePassband(IfAfMode mode,int sign)
    {
        var analog=new IfAfDemodulator(mode);
        var reference=new IfAfDemodulator(mode);
        analog.SetSoftwareCorrection(true,sign*1000);
        Complex corrected=Complex.Zero,uncorrected=Complex.Zero;
        for(int i=0;i<24000;i++)
        {
            float x=(float)(.3*Math.Cos(Math.Tau*(12000+sign*3900)*i/48000));
            double y=analog.Process(x),z=reference.Process(x);
            if(i<12000)continue;
            corrected+=y*Complex.FromPolarCoordinates(1,-Math.Tau*2900*i/48000);
            uncorrected+=z*Complex.FromPolarCoordinates(1,-Math.Tau*3900*i/48000);
        }
        Assert.True(corrected.Magnitude>10*uncorrected.Magnitude);
    }

    [Theory]
    [InlineData(IfAfMode.Usb,1)]
    [InlineData(IfAfMode.Lsb,-1)]
    public void AnalogSoftwareCorrectionMovesToneAndDigitalOutputBypassesIt(IfAfMode mode,int sign)
    {
        const int rate=48000;
        var analog=new IfAfDemodulator(mode);
        var digital=new IfAfDemodulator(sign>0?IfAfMode.UsbDigital:IfAfMode.LsbDigital);
        var reference=new IfAfDemodulator(digital.Mode);
        analog.SetSoftwareCorrection(true,sign*200);
        digital.SetSoftwareCorrection(true,sign*200);
        Complex desired=Complex.Zero,old=Complex.Zero;
        for(int i=0;i<rate;i++)
        {
            float x=(float)(.3*Math.Cos(Math.Tau*(12000+sign*1200)*i/rate));
            double y=analog.Process(x);
            Assert.Equal(reference.Process(x),digital.Process(x));
            if(i<rate/2)continue;
            desired+=y*Complex.FromPolarCoordinates(1,-Math.Tau*1000*i/rate);
            old+=y*Complex.FromPolarCoordinates(1,-Math.Tau*1200*i/rate);
        }
        Assert.True(desired.Magnitude>20*old.Magnitude);
    }
}
