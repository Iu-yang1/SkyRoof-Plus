using Google.Protobuf;
using SkyRoof.Remote.Foundation.IcomLan;
using SkyRoof.Remote.Ipc;
using SkyRoof.RemoteDesktop;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class RemoteRfScopeAdapterTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void WireGeometryRestoresOriginalScopeRendererCoordinates(int mode)
    {
        var wire = new IcomLanRfScopeFrame(1, (byte)mode, false, 435625000, 435675001,
            Enumerable.Repeat((byte)80, 475).ToArray());
        var packet = new StationSignalFrame { Payload = ByteString.CopyFrom(wire.Encode()) };
        var decoded = RemoteRfScopeAdapter.Decode(StationSignalKind.StationSignalRfSub, packet);
        Assert.NotNull(decoded);
        Assert.Equal(wire.LowerHz, decoded.Geometry.LowerFrequencyHz);
        Assert.Equal(wire.UpperHz, decoded.Geometry.UpperFrequencyHz);
        Assert.Equal(wire.Samples, decoded.Samples);
        Assert.True(decoded.SweepComplete);
        Assert.Null(RemoteRfScopeAdapter.Decode(StationSignalKind.StationSignalRfMain, packet));
    }
}
