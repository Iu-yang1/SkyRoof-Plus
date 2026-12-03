using SkyRoof.Remote.Foundation.Media;

namespace SkyRoof.Remote.Foundation.IcomLan;

public sealed partial class IcomLanAudioSocket
{
    private const int PcmSendTimeoutMilliseconds = 80;

    public void SendPcm(ReadOnlySpan<short> samples, IcomLanAudioCodec codec, CancellationToken ct)
    {
        EnsureConnected();
        int maxSamples = MaxPacketSamples(codec);
        _sendLock.Wait(ct);
        try
        {
            for (int offset = 0; offset < samples.Length; offset += maxSamples)
            {
                ct.ThrowIfCancellationRequested();
                int count = Math.Min(maxSamples, samples.Length - offset);
                byte[] packet = EncodeNextPacket(samples.Slice(offset, count), codec);
                _socket.Send(packet, packet.Length);
            }
        }
        finally { _sendLock.Release(); }
    }

    private void EnsureConnected()
    {
        if (_heartbeat is null || _lifetime.IsCancellationRequested)
            throw new IOException("Native audio session is not connected.");
    }

    private static int MaxPacketSamples(IcomLanAudioCodec codec) =>
        codec == IcomLanAudioCodec.Lpcm16Mono ? 682 : 1364;

    private byte[] EncodeNextPacket(ReadOnlySpan<short> samples, IcomLanAudioCodec codec) =>
        IcomLanAudioPacketCodec.EncodeTransmit(samples, LocalSid, RemoteSid,
            unchecked(_txOuterSequence++), unchecked(_txAudioSequence++), codec);

    // Called only by the owner's paced TX worker. No PTT is asserted here.
    public async Task SendPcmAsync(ReadOnlyMemory<short> samples,
        IcomLanAudioCodec codec, CancellationToken ct)
    {
        EnsureConnected();
        int maxSamples = MaxPacketSamples(codec);
        await _sendLock.WaitAsync(ct);
        try
        {
            for (int offset = 0; offset < samples.Length; offset += maxSamples)
            {
                int count = Math.Min(maxSamples, samples.Length - offset);
                byte[] packet = EncodeNextPacket(samples.Span.Slice(offset, count), codec);
                await _socket.SendAsync(packet, ct);
            }
        }
        finally { _sendLock.Release(); }
    }
}
