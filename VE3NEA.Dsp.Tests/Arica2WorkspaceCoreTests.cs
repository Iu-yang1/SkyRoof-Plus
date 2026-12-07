using SkyRoof.Telemetry;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class Arica2WorkspaceCoreTests
{
    [Fact]
    public void OfficialSavedResponseDecodes()
    {
        byte[] frame = Convert.FromHexString("94A662B2A68A6094A662B2A688E103F0736176656420274141412720617420626F783A2031");
        var decoded = Assert.IsType<Arica2MessageResponse>(Arica2MessageDecoder.Decode(frame));
        Assert.Equal("JS1YSE", decoded.Destination);
        Assert.Equal(Arica2ResponseKind.Saved, decoded.Kind);
        Assert.Equal(1, decoded.Slot);
        Assert.Equal("AAA", decoded.Message);
        var box = new Arica2Mailbox();
        Assert.False(box.Apply(decoded, "BG5JSU", Arica2MessageType.Upload, null, "AAA", DateTimeOffset.UnixEpoch));
        Assert.False(box.Apply(decoded, "JS1YSE", Arica2MessageType.Upload, null, "BBB", DateTimeOffset.UnixEpoch));
        Assert.True(box.Apply(decoded, "JS1YSE", Arica2MessageType.Upload, null, "AAA", DateTimeOffset.UnixEpoch));
        Assert.Equal("AAA", box.Snapshot()[0].Message);
    }

    [Fact]
    public void ConfirmFragmentsDoNotAssumeMissingSlotsEmpty()
    {
        var box = new Arica2Mailbox();
        var now = DateTimeOffset.UnixEpoch;
        var first = Arica2MessageDecoder.Classify("BG5JSU", "JI1IZR_01|JA0FKM_02|");
        var second = Arica2MessageDecoder.Classify("BG5JSU", "JS1YSE_15|");
        Assert.Equal(Arica2ResponseKind.SlotList, first.Kind);
        Assert.True(box.Apply(first, "BG5JSU", Arica2MessageType.Confirm, null, null, now));
        Assert.True(box.Apply(second, "BG5JSU", Arica2MessageType.Confirm, null, null, now));
        Assert.Equal("JI1IZR", box.Snapshot()[0].Callsign);
        Assert.Equal("JA0FKM", box.Snapshot()[1].Callsign);
        Assert.Equal("JS1YSE", box.Snapshot()[14].Callsign);
        Assert.Equal(Arica2SlotState.Unknown, box.Snapshot()[2].State);
        var empty = Arica2MessageDecoder.Classify("BG5JSU", "the cell is empty");
        Assert.True(box.Apply(empty, "BG5JSU", Arica2MessageType.Download, 3, null, now));
        Assert.Equal(Arica2SlotState.Empty, box.Snapshot()[2].State);
        var renewed = Arica2MessageDecoder.Classify("BG5JSU", "your message is renewed. 'CQdxFMjp'at 2");
        Assert.Equal(Arica2ResponseKind.Renewed, renewed.Kind);
        Assert.Equal(2, renewed.Slot);
        Assert.Equal("CQdxFMjp", renewed.Message);
    }

    [Fact]
    public void CaptureImportPreservesSeparateCommandsAndConflicts()
    {
        static byte[] Packet(int command, byte value)
        {
            var frame = new byte[100];
            frame[0] = (byte)command; frame[2] = 0x20; frame[3] = value;
            frame[4] = 0xC0; frame[5] = 0xDB;
            return frame;
        }
        var session = new Arica2CaptureSession();
        session.Accept(Packet(0x76, 1));
        session.Accept(Packet(0x76, 2));
        session.Accept(Packet(0x6E, 3));
        using var writer = new StringWriter();
        session.WriteKissLog(writer);
        Assert.Contains("DB DC DB DD", writer.ToString());
        using var reader = new StringReader(writer.ToString());
        var restored = Arica2CaptureSession.ReadKissLog(reader);
        Assert.Equal(new[] { 0x6E, 0x76 }, restored.CommandIds);
        Assert.Equal(1, restored.Progress(0x76)!.Received);
        Assert.Equal(1, restored.Progress(0x76)!.Conflicts);
        Assert.Equal(0, restored.Progress(0x6E)!.Conflicts);
    }

    [Fact]
    public void ArchiveCheckpointRoundTripsAndKeepsHistory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "skyroof-arica-" + Guid.NewGuid().ToString("N"));
        try
        {
            var archive = new Arica2CaptureArchive(dir);
            var session = new Arica2CaptureSession();
            byte[] frame = new byte[100];
            frame[0] = 0x76; frame[2] = 0x20;
            session.Accept(frame);
            string first = archive.NewPath();
            archive.Checkpoint(first, session);
            frame[2] = 0x40;
            session.Accept(frame);
            archive.Checkpoint(first, session);
            Assert.Equal(2, archive.Read(first).Progress(0x76)!.Received);
            string second = archive.NewPath();
            archive.Checkpoint(second, new Arica2CaptureSession());
            Assert.Equal(2, archive.List().Count);
            Assert.Equal(2, archive.Read(first).Progress(0x76)!.Received);
            Assert.Empty(archive.Read(second).CommandIds);
            Assert.Empty(Directory.EnumerateFiles(dir, "*.tmp"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void GaussianWaveformAndIqPreserveLengthAndDeviation()
    {
        var options = new Arica2WaveformOptions();
        byte[] symbols = Enumerable.Repeat((byte)1, 100).ToArray();
        var baseband = Arica2Waveform.CreateBaseband(symbols, options);
        var iq = Arica2Waveform.CreateIq(symbols, options);
        Assert.Equal(1000, baseband.Length);
        Assert.Equal(baseband.Length, iq.Length);
        Assert.All(baseband, x => Assert.Equal(0.5f, x, 5));
        Assert.All(iq, x => Assert.Equal(0.5, x.Magnitude, 10));
        var delta = iq[500] / iq[499];
        Assert.Equal(1200, delta.Phase * 48000 / (2 * Math.PI), 8);
        var inverted = Arica2Waveform.CreateBaseband(symbols, options with { Invert = true });
        Assert.Equal(-0.5f, inverted[500], 5);
    }
}
