using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class RemoteDecoderPresentationTests
{
    [Fact]
    public void CwMatchesTranscriptByStableAssociationEvenAfterTrackIdChanges()
    {
        const string json = """
            {"mode":"DeepCW","state":"Ready","tracks":[{"id":9,"associationHintId":77,"frequencyHz":900,"snrDb":15,"active":true}],
             "transcripts":[{"trackId":1,"associationHintId":77,"committedText":"CQ BG5JSU","provisionalText":"K"}]}
            """;
        string display = RemoteDecoderPresentation.Format(StationSignalKind.StationSignalCw, json);
        Assert.Contains("CQ BG5JSU", display);
        Assert.Contains("Provisional: K", display);
    }

    [Fact]
    public void TelemetryKeepsDecodedFieldsAndUnverifiedCrcDistinct()
    {
        const string json = """
            {"state":"frame","config":{"satellite":"Test","noradId":123},"length":4,"hex":"DEADBEEF",
             "fields":[{"name":"Voltage","value":"7.2 V"}]}
            """;
        string display = RemoteDecoderPresentation.Format(StationSignalKind.StationSignalTelemetry, json);
        Assert.Contains("CRC/FEC UNVERIFIED", display);
        Assert.Contains("Voltage: 7.2 V", display);
        Assert.Contains("HEX: DEADBEEF", display);
    }
}
