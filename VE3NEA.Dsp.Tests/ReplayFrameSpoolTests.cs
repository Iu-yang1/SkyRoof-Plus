using SkyRoof.RemoteDesktop;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class ReplayFrameSpoolTests
{
    [Fact]
    public void HistoryRetainsExactUtf8PayloadsAcrossRandomReadsAndClear()
    {
        using var spool = new ReplayFrameSpool();
        var locations = Enumerable.Range(0, 10000).Select(index => spool.Append(Payload(index))).ToArray();
        foreach (int index in new[] { 9999, 0, 513, 9, 9999, 100 })
            Assert.Equal(Payload(index), spool.Read(locations[index]));
        spool.Clear();
        Assert.Equal("new", spool.Read(spool.Append("new")));
    }

    private static string Payload(int index) => $"{{\"index\":{index},\"value\":\"遥测-{new string('A', 4096)}\"}}";
}
