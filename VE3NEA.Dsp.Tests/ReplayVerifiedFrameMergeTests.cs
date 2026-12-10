using SkyRoof.RemoteDesktop;
using Xunit;

public class ReplayVerifiedFrameMergeTests
{
    [Fact]
    public void MergesAttemptsButRetainsRepeatedTransmissionsAndSeparateRecordings()
    {
        var merge = new ReplayVerifiedFrameMerge();
        string Frame(string recording, double time, bool crc = true) => System.Text.Json.JsonSerializer.Serialize(new
        { recordingId = recording, noradId = 101101, framing = "HADES", innerTransport = false, hex = "AABB", recordingSeconds = time, crcValid = crc });
        merge.Add("a", Frame("r", 1));
        merge.Add("a", Frame("r", 1.1));
        merge.Add("b", Frame("r", 1.02));
        merge.Add("b", Frame("r", 1.12));
        merge.Add("b", Frame("r", 9));
        merge.Add("b", Frame("s", 1));
        merge.Add("b", Frame("r", 3, false));
        Assert.Equal(4, merge.Count);
        Assert.Equal(4, merge.Export().Count());
    }
}
