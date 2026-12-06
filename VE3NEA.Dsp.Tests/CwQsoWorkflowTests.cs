using SkyRoof.CW;
using Xunit;

namespace VE3NEA.Dsp.Tests;
public sealed class CwQsoWorkflowTests
{
    private static readonly CwQsoFields Fields=new("K1ABC","BG5JSU","5NN","579");

    [Fact]
    public void TemplateExpansionUsesExplicitFieldsAndValidatesWireLength()
    {
        Assert.Equal("K1ABC DE BG5JSU 5NN",CwMacroTemplate.Expand("{CALL} DE {MYCALL} {RST}",Fields));
        Assert.Throws<ArgumentException>(()=>CwMacroTemplate.Expand("{CALL}",Fields with {Call=""}));
        Assert.Throws<ArgumentException>(()=>CwMacroTemplate.Validate("{UNKNOWN}"));
        Assert.Throws<ArgumentException>(()=>CwMacroTemplate.Expand("{MYCALL} {MYCALL} {MYCALL} {MYCALL} {MYCALL}",Fields));
        Assert.Equal("599",CwQsoFields.NormalizeRst("5NN"));
    }

    [Fact]
    public void ESMPreparationIsPureAndReviewDoesNotCreateTransmission()
    {
        Assert.Equal("K1ABC 5NN 5NN K",CwMacroTemplate.Expand(CwQsoWorkflow.Template(CwQsoStep.Report),Fields));
        Assert.Equal(CwQsoStep.Confirm,CwQsoWorkflow.AfterAccepted(CwQsoStep.Report));
        Assert.Equal(CwQsoStep.Review,CwQsoWorkflow.AfterAccepted(CwQsoStep.Confirm));
        Assert.Throws<InvalidOperationException>(()=>CwQsoWorkflow.Template(CwQsoStep.Review));
    }

    [Theory]
    [InlineData(550,-50)]
    [InlineData(750,150)]
    [InlineData(600,0)]
    public void NativeCwTuneUsesSignedPitchAndStableReference(double af,double expected)
    {
        DateTime now=DateTime.UtcNow;
        var anchor=(now.AddMilliseconds(-200),145900000d);
        Assert.True(CwTuneGeometry.TryDelta(af,now,anchor,145900000d,out double delta));
        Assert.Equal(expected,delta);
        Assert.False(CwTuneGeometry.TryDelta(af,now,anchor,145900100d,out _));
        Assert.False(CwTuneGeometry.TryDelta(af,now,anchor,double.NaN,out _));
        Assert.False(CwTuneGeometry.TryDelta(af,now.AddSeconds(2),anchor,145900000d,out _));
    }

    [Theory]
    [InlineData(3,1,1)]
    [InlineData(7,1,-1)]
    [InlineData(3,-1,-1)]
    [InlineData(7,-1,1)]
    [InlineData(1,1,0)]
    public void CwModeUsesConfiguredNormalSide(byte mode,int normal,int sign)
    {
        Assert.Equal(sign,CwTuneGeometry.CwSide(mode,normal));
    }

    [Theory]
    [InlineData(750,600,1,80,230)]
    [InlineData(750,600,-1,80,-70)]
    [InlineData(600,600,1,80,80)]
    public void CwTuneTransfersAfcResidualExactlyOnce(double af,double pitch,int sign,double residual,double expected)
    {
        Assert.True(CwTuneGeometry.TryRfDelta(af,pitch,sign,145900000+residual,145900000,out double delta));
        Assert.Equal(expected,delta);
        Assert.False(CwTuneGeometry.TryRfDelta(af,pitch,0,145900000,145900000,out _));
    }

    [Fact]
    public void MixerCoordinatesUseSampleIntervalsNotLatestDelivery()
    {
        DateTime end=DateTime.UtcNow;
        var timeline=new CwRfTimeline();
        timeline.Record(end.AddMilliseconds(-100),end,145900000,145900010);
        Assert.True(timeline.TryGet(end.AddMilliseconds(-50),out double rf));
        Assert.Equal(145900005,rf,3);
        Assert.False(timeline.TryGet(end.AddMilliseconds(1),out _));
        timeline.Record(end,end,double.NaN,double.NaN);
        Assert.False(timeline.TryGet(end,out _));
    }

    [Fact]
    public void TimelineOnlyAppendsNewCommittedCharacters()
    {
        var timeline=new CwActivityLog();
        DateTime now=DateTime.UtcNow;
        timeline.ObserveRx("1:H2","CQ",now);
        timeline.ObserveRx("1:H2","CQ",now);
        timeline.ObserveRx("1:H2","CQ DE K1ABC",now);
        timeline.Add(now,"TX accepted","K1ABC DE BG5JSU");
        Assert.Equal(3,timeline.Entries.Count);
        Assert.Equal(" DE K1ABC",timeline.Entries[1].Text);
    }
}
