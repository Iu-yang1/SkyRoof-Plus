using SkyRoof.Telemetry;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class Arica2WorkspaceCoreTests
{
    [Fact]
    public async Task ExternalKissClientSendsApplicationPayloadAndReadsFragmentedFrame()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        await using var client = new Arica2KissClient();
        await client.ConnectAsync("127.0.0.1", port, token);
        using var peer = await listener.AcceptTcpClientAsync(token);
        var stream = peer.GetStream();
        byte[] payload = Arica2Protocol.ImageRequest("BG5JSU", 0);
        byte[] expected = Arica2Protocol.EncodeKiss(payload);
        await client.QueueAsync(payload, 0, token);
        var received = new byte[expected.Length];
        await stream.ReadExactlyAsync(received, token);
        Assert.Equal(expected, received);

        byte[] reply = Arica2Protocol.EncodeKiss(new byte[] { 0xC0, 0xDB, 0x42 });
        await stream.WriteAsync(reply.AsMemory(0, 3), token);
        await stream.WriteAsync(reply.AsMemory(3), token);
        await using var reader = client.ReadAsync(token).GetAsyncEnumerator(token);
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(0, reader.Current.Port);
        Assert.Equal(new byte[] { 0xC0, 0xDB, 0x42 }, reader.Current.Payload);
    }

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
    public void AssociatedCaptureRequiresDistinctMatchesAndRevokesOnConflict()
    {
        static byte[] Packet(int command, int id)
        {
            var frame = new byte[100];
            frame[0] = (byte)command; frame[1] = (byte)(id >> 3); frame[2] = (byte)(id << 5);
            for (int i = 3; i < frame.Length; i++) frame[i] = (byte)(i + id * 13);
            return frame;
        }
        var session = new Arica2CaptureSession();
        session.Accept(Packet(1, 1)); session.Accept(Packet(1, 2));
        session.Accept(Packet(2, 1)); session.Accept(Packet(2, 3));
        Assert.Single(session.Associated(1)!.SourceCommands);
        session.Accept(Packet(2, 2));
        Assert.Equal(new[] { 1, 2 }, session.Associated(1)!.SourceCommands);
        Assert.Equal(3, session.Associated(1)!.Progress.Received);
        Assert.Equal(2, session.Progress(1)!.Received);
        var conflict = Packet(2, 2); conflict[3] ^= 1;
        session.Accept(conflict);
        Assert.Single(session.Associated(1)!.SourceCommands);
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
    public void TransactionChecksMissionWindowAndActualStopAcknowledgement()
    {
        var now = DateTimeOffset.UnixEpoch;
        var mission = new Arica2MissionWindow("pass1", Arica2MissionMode.Image, now, now.AddMinutes(5));
        var request = new Arica2TxRequest("pass1", "BG5JSU", Arica2MissionMode.Image, GroupIndex: 4);
        var tx = new Arica2TxTransaction(request);
        Assert.False(tx.TryBegin("pass1", mission, now, TimeSpan.FromSeconds(2), now.AddSeconds(1), true));
        Assert.False(tx.TryBegin("pass1", mission, now, TimeSpan.FromSeconds(1), now.AddSeconds(5), false));
        Assert.True(tx.TryBegin("pass1", mission, now, TimeSpan.FromSeconds(1), now.AddSeconds(5), true));
        tx.Stop();
        Assert.True(tx.StopRequested);
        Assert.Equal(Arica2TransactionState.Transmitting, tx.State);
        tx.MarkStopped();
        Assert.Equal(Arica2TransactionState.Cancelled, tx.State);
        Assert.False(tx.TryBegin("pass1", mission, now, TimeSpan.FromSeconds(1), now.AddSeconds(5), true));
        var stale = new Arica2TxTransaction(request);
        Assert.False(stale.TryBegin("pass2", mission, now, TimeSpan.FromSeconds(1), now.AddSeconds(5), true));
        Assert.Equal(Arica2TransactionState.Cancelled, stale.State);
    }

    [Fact]
    public void TransactionCountsUniqueObservedDataAndDoesNotAutomaticallyResend()
    {
        var now = DateTimeOffset.UnixEpoch;
        var mission = new Arica2MissionWindow("p", Arica2MissionMode.Image, now, now.AddMinutes(1));
        var tx = new Arica2TxTransaction(new("p", "BG5JSU", Arica2MissionMode.Image, GroupIndex: 4));
        Assert.True(tx.TryBegin("p", mission, now, TimeSpan.FromSeconds(1), now.AddSeconds(5), true));
        tx.MarkTransmitted(now.AddSeconds(1), TimeSpan.FromSeconds(4));
        Assert.False(tx.ObserveImagePacket(100, true, now.AddSeconds(2)));
        Assert.True(tx.ObserveImagePacket(101, true, now.AddSeconds(2)));
        Assert.False(tx.ObserveImagePacket(101, true, now.AddSeconds(2)));
        Assert.False(tx.ObserveImagePacket(102, false, now.AddSeconds(2)));
        tx.Tick(now.AddSeconds(5));
        Assert.Equal(Arica2TransactionState.ResponseObserved, tx.State);
        Assert.Equal(1, tx.ObservedPackets);
        Assert.False(tx.TryBegin("p", mission, now.AddSeconds(6), TimeSpan.FromSeconds(1), now.AddSeconds(15), true));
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
