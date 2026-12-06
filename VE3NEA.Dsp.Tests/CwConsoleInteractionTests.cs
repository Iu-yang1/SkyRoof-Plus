using SkyRoof;
using SkyRoof.CW;
using Xunit;

namespace VE3NEA.Dsp.Tests;
public sealed class CwConsoleInteractionTests
{
    [Fact]
    public void SpeedEditSurvivesPollingUntilAppliedReadback()
    {
        var draft=new CwSpeedDraft();
        draft.Observe(19.96);
        Assert.Equal(20m,draft.Value);
        draft.Edit(27m);
        draft.Observe(20.1);
        Assert.Equal(27m,draft.Value);
        Assert.True(draft.Dirty);
        Assert.Equal(20.1,draft.Actual);
        draft.AcceptApplied(26.92);
        Assert.False(draft.Dirty);
        Assert.Equal(26.9m,draft.Value);
    }

    [Theory]
    [InlineData("",false)]
    [InlineData("   ",false)]
    [InlineData("CQ DE BG5JSU",true)]
    [InlineData("你好",false)]
    [InlineData("1234567890123456789012345678901",false)]
    public void ComposerUsesHardwareValidation(string text,bool canSend)
    {
        var preview=CwComposerPreview.Evaluate(text,20);
        Assert.Equal(canSend,preview.CanSend);
        Assert.Equal(canSend,preview.Seconds.HasValue);
        Assert.Null(CwComposerPreview.Evaluate(text,null).Seconds);
    }

    [Fact]
    public void LiveTranscriptRefreshPreservesOperatorSelection()
    {
        using var view=new CwSelectedLaneView();
        var now=DateTime.UtcNow;
        var track=new CwSignalTrack(Id:1,FrequencyHz:700,SnrDb:8,DriftHzPerSecond:0,
            FirstSeenUtc:now,LastSeenUtc:now,Confirmed:true,Active:true,Ambiguous:false,
            FrequencySigmaHz:1,MergeGroupId:0,IdentityConfidence:.9,AssociationHintId:2);
        var slot=new CwConsoleLaneSlot(0,CwConsolePresentation.Identity(track),track,true);
        view.UpdateLane(slot,new(1,2,"CQ DE BG5JSU","",Array.Empty<CwTranscriptSymbol>(),now));
        view.TranscriptControl.Select(6,6);
        view.UpdateLane(slot,new(1,2,"CQ DE BG5JSU 599","",Array.Empty<CwTranscriptSymbol>(),now.AddSeconds(1)));
        Assert.Equal("BG5JSU",view.TranscriptControl.SelectedText);
    }
}
