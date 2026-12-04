using System.Buffers.Binary;
using System.Text;
using SkyRoof.Orbit.Contracts;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class WsjtxEchoEventTests
{
    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes,value);
        return bytes;
    }
    private static byte[] Text(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        return [..U32((uint)bytes.Length),..bytes];
    }
    private static byte[] Header(uint type) => [..U32(0xadbccbda),..U32(3),..U32(type),..Text("RX")];

    [Theory]
    [InlineData(true,false,false,true)]
    [InlineData(false,false,false,false)]
    [InlineData(true,true,false,false)]
    [InlineData(true,false,true,false)]
    public void DecodeRejectsReplayLowConfidenceAndOffAir(bool fresh,bool low,bool off,bool accepted)
    {
        byte[] packet = [..Header(2), fresh?(byte)1:(byte)0, ..U32(7500), ..U32(0),
            0,0,0,0,0,0,0,0,..U32(1840),..Text("+"),..Text("CQ BG5JSU OL79"),
            low?(byte)1:(byte)0,off?(byte)1:(byte)0];
        var parsed = WsjtxEchoEvent.Parse(packet);
        Assert.Equal(accepted, parsed is WsjtxEchoEvent.Decode);
        Assert.Null(WsjtxEchoEvent.Parse(packet[..^1]));
    }

    [Fact]
    public void DecodeMidnightUsesPreviousUtcDate()
    {
        var now = new DateTime(2026,12,4,0,0,3,DateTimeKind.Utc);
        Assert.Equal(now.Date.AddSeconds(-7.5).Ticks/75_000_000,
            WsjtxEchoEvent.ResolveFt4Slot(now,86_392_500));
    }
}
