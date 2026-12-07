using SkyRoof.Telemetry;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class Arica2ProtocolTests
{
    [Fact]
    public void LocalKissUplinkRoundTripsEveryOperation()
    {
        var vectors = new[]
        {
            (Arica2Protocol.ImageRequest("BG5JSU", 12), "image", 12, 0, ""),
            (Arica2Protocol.MessageRequest("BG5JSU", Arica2MessageType.Download, 20), "download", 0, 20, ""),
            (Arica2Protocol.MessageRequest("BG5JSU", Arica2MessageType.Upload, message: "ABCDEFGH"), "upload", 0, 0, "ABCDEFGH"),
            (Arica2Protocol.MessageRequest("BG5JSU", Arica2MessageType.Confirm), "confirm", 0, 0, ""),
            (Arica2Protocol.MessageRequest("BG5JSU", Arica2MessageType.Parrot, message: "73"), "parrot", 0, 0, "73")
        };
        foreach (var (bytes, name, g, s, m) in vectors)
        {
            Assert.True(Arica2Protocol.TryDecodeUplink(bytes, out var call, out var op, out int group, out int slot, out var msg));
            Assert.Equal("BG5JSU", call);
            Assert.Equal((name, g, s, m), (op, group, slot, msg));
            Assert.False(Arica2Protocol.TryDecodeUplink(Arica2Protocol.AppendFcs(bytes), out _, out _, out _, out _, out _));
        }
    }

    [Fact]
    public void BeaconEndIsOneShotAndRequiresIdentifiedLane()
    {
        var detector = new Arica2BeaconDetector();
        var t = DateTimeOffset.UnixEpoch;
        Assert.Null(detector.Observe("other", false, true, t));
        Assert.Null(detector.Observe("other", false, false, t.AddSeconds(1.8)));
        Assert.Null(detector.Observe("sat", true, true, t.AddSeconds(2)));
        Assert.Null(detector.Observe("sat", true, false, t.AddSeconds(3)));
        Assert.Equal(t.AddSeconds(2), detector.Observe("sat", true, false, t.AddSeconds(3.5)));
        Assert.Null(detector.Observe("sat", true, false, t.AddSeconds(4)));
        detector.Reset();
        Assert.Null(detector.Observe("sat", true, false, t.AddSeconds(5)));
    }

    [Fact]
    public void OfficialUplinkVectors()
    {
        Assert.Equal(Convert.FromHexString("42F8BD50004A5331595345414141000000000015E5"),
            Arica2Protocol.AppendFcs(Arica2Protocol.MessageRequest("JS1YSE", Arica2MessageType.Upload, message: "AAA")));
        Assert.Equal(Convert.FromHexString("42F8BD42804A53315953450000000000000000BED5"),
            Arica2Protocol.AppendFcs(Arica2Protocol.MessageRequest("JS1YSE", Arica2MessageType.Download, 5)));
        Assert.Equal(Convert.FromHexString("42F8BD80804A533159534500000000000000009873"),
            Arica2Protocol.AppendFcs(Arica2Protocol.ImageRequest("JS1YSE", 0)));
    }

    [Fact]
    public void CommandsAndKiss()
    {
        var frame = Arica2Protocol.ImageRequest("JA1AA", 12);
        Assert.Equal(19, frame.Length);
        Assert.Equal(0x8C, frame[4]);
        Assert.Equal((byte)0x20, frame[10]);
        Assert.Equal(0x60, Arica2Protocol.MessageRequest("BG5JSU", Arica2MessageType.Confirm)[3]);
        Assert.Equal(0x70, Arica2Protocol.MessageRequest("BG5JSU", Arica2MessageType.Parrot, message: "73")[3]);
        Assert.Equal(Convert.FromHexString("C000DBDCDBDD42C0"), Arica2Protocol.EncodeKiss(new byte[] { 0xC0, 0xDB, 0x42 }));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(25)]
    [InlineData(70)]
    [InlineData(233)]
    [InlineData(325)]
    public void PacketIdRoundTrip(int id)
    {
        var frame = Packet(0x76, id);
        frame[2] |= 0x1F;
        Assert.True(Arica2Protocol.TryReadImagePacket(frame, out int command, out int number));
        Assert.Equal(0x76, command);
        Assert.Equal(id, number);
    }

    [Fact]
    public void ImageReblocksAcrossRingAndDetectsGaps()
    {
        // Synthetic framing fixture, not a decodable camera JPEG.
        byte[] jpeg = new byte[200];
        jpeg[0] = 0xFF; jpeg[1] = 0xD8; jpeg[2] = 0xFF; jpeg[3] = 0xDB;
        jpeg[^2] = 0xFF; jpeg[^1] = 0xD9;
        for (int i = 4; i < jpeg.Length - 2; i++) jpeg[i] = (byte)(1 + i % 127);
        var raw = new List<byte>();
        for (int i = 0; i < jpeg.Length; i++)
        {
            if (i % 96 == 0) raw.Add((byte)(i / 96));
            raw.Add(jpeg[i]);
        }
        byte[] ring = new byte[325 * 97];
        int offset = 324 * 97 + 33;
        for (int i = 0; i < raw.Count; i++) ring[(offset + i) % ring.Length] = raw[i];
        var store = new Arica2ImagePackets(0x76);
        byte[] Frame(int id)
        {
            var frame = Packet(0x76, id);
            Array.Copy(ring, (id - 1) * 97, frame, 3, 97);
            return frame;
        }
        Assert.Equal(Arica2PacketResult.Added, store.Add(Frame(325)));
        Assert.Equal(Arica2PacketResult.Added, store.Add(Frame(2)));
        Assert.Null(store.ExtractContiguousJpeg());
        Assert.Equal(Arica2PacketResult.Added, store.Add(Frame(1)));
        Assert.Equal(jpeg, store.ExtractContiguousJpeg());
        Assert.Equal(3, store.Count);
        Assert.Equal(2, store.ReceivedInGroup(0));
        Assert.Equal(1, store.ReceivedInGroup(12));
        Assert.Equal(Arica2PacketResult.Duplicate, store.Add(Frame(1)));
        var conflict = Frame(1); conflict[4] ^= 1;
        Assert.Equal(Arica2PacketResult.Conflict, store.Add(conflict));
        Assert.Equal(Arica2PacketResult.OtherCommand, store.Add(Packet(0x6E, 1)));
        Assert.Equal(jpeg, store.ExtractContiguousJpeg());
    }

    [Fact]
    public void KissDecoderHandlesFragmentationAndMalformedEscapes()
    {
        var parser = new KissDataDecoder(19);
        Assert.Empty(parser.Feed(new byte[] { 0xFF, 0xC0, 0x00, 0xDB }));
        var decoded = Assert.Single(parser.Feed(new byte[] { 0xDC, 0xDB, 0xDD, 0xC0 }));
        Assert.Equal(0, decoded.Port);
        Assert.Equal(new byte[] { 0xC0, 0xDB }, decoded.Payload);
        Assert.Empty(parser.Feed(new byte[] { 0x00, 0xDB, 0xFF, 0xC0, 0x01, 0x44, 0xC0 }));
        var recovered = Assert.Single(parser.Feed(new byte[] { 0x10, 0x42, 0xC0 }));
        Assert.Equal(1, recovered.Port);
        Assert.Equal(new byte[] { 0x42 }, recovered.Payload);
        Assert.Empty(parser.Feed(Arica2Protocol.EncodeKiss(new byte[20])));
        Assert.Single(parser.Feed(Arica2Protocol.EncodeKiss(new byte[19])));
    }

    [Fact]
    public void G3ruhSymbolsMatchIndependentPythonVector()
    {
        var payload = Arica2Protocol.MessageRequest("JS1YSE", Arica2MessageType.Upload, message: "AAA");
        var symbols = Arica2G3ruh.Encode(payload, 32, 4);
        Assert.Equal(457, symbols.Length);
        Assert.Equal("C3BEA2D3ED74DE4C67A7784CA839F5C8127C9851ACF3807E747C68AFBF66978B",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(symbols)));
    }

    [Fact]
    public void GroupProgressIsSnapshotAndDoesNotCountDuplicatesOrConflicts()
    {
        var store = new Arica2ImagePackets(0x76);
        var empty = store.GetProgress();
        Assert.Equal(13, empty.Groups.Count);
        Assert.Equal(0, empty.SuggestedGroupIndex);
        Assert.Equal(325, empty.Groups.Sum(g => g.Missing));
        store.Add(Packet(0x76, 1));
        store.Add(Packet(0x76, 1));
        var conflict = Packet(0x76, 1);
        conflict[3] = 1;
        store.Add(conflict);
        var progress = store.GetProgress();
        Assert.Equal(1, progress.Received);
        Assert.Equal(1, progress.Conflicts);
        Assert.Equal(1, progress.Groups[0].Received);
        Assert.Equal(Enumerable.Range(2, 24), progress.Groups[0].MissingPacketIds);
        Assert.Equal(1, progress.SuggestedGroupIndex);
        Assert.Equal(0, empty.Received);
        for (int id = 2; id <= 325; id++) store.Add(Packet(0x76, id));
        var complete = store.GetProgress();
        Assert.Null(complete.SuggestedGroupIndex);
        Assert.All(complete.Groups, g => Assert.Empty(g.MissingPacketIds));
        Assert.Null(store.ExtractContiguousJpeg());
    }

    private static byte[] Packet(int command, int id)
    {
        var result = new byte[100];
        result[0] = (byte)command;
        result[1] = (byte)(id >> 3);
        result[2] = (byte)((id & 7) << 5);
        return result;
    }
}
