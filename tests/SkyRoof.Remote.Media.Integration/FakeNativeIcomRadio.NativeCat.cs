using System.Buffers.Binary;
using System.Net;
using SkyRoof.Remote.Foundation.IcomLan;

internal sealed partial class FakeNativeIcomRadio
{
    private readonly CancellationTokenSource _nativeCatDone = new();
    private readonly FakeNativeSatelliteState _catState = new();
    private int _nextPttOnAckDelayMs;
    private readonly FakeNativeIc705State _ic705 = new();
    private int _dropNextPttOnAck;
    public bool Ic705Ptt => _ic705.Ptt;
    public int Ic705PttOnWrites => _ic705.PttOnWrites;
    public int Ic705PttOffWrites => _ic705.PttOffWrites;
    public void DropNextPttOnAck() => Interlocked.Exchange(ref _dropNextPttOnAck, 1);

    public void DelayNextPttOnAck(int milliseconds) => Interlocked.Exchange(ref _nextPttOnAckDelayMs, milliseconds);

    public void SetOperatingMode(bool satellite, bool split) => _catState.SetOperatingMode(satellite, split);

    public void SetRepeater(byte duplex) => _catState.SetRepeater(duplex);

    public void SeedOrphanedCw() => _catState.SeedOrphanedCw();
    public int CwStops => _catState.CwStops;
    public string LastCw => _catState.LastCw;
    public int ToneWrites => _catState.ToneWrites;
    public bool TxTone670 => _catState.TxTone670;
    public bool RxToneUnchanged => _catState.RxToneUnchanged;
    public bool TxToneOff => _catState.TxToneOff;

    public void FinishNativeCat() => _nativeCatDone.Cancel();

    private async Task ServeNativeCatAsync(IPEndPoint peer, uint local, CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, _nativeCatDone.Token);
        ushort sequence = 2; // first two readbacks belong to the initial probe
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                byte[] packet = (await _civ.ReceiveAsync(lifetime.Token)).Buffer;
                if (!IcomLanCivPacketCodec.TryRead(packet, CivSid, local, out var payload)) continue;
                byte[] frame = payload.ToArray();
                if (frame.Length < 6 || frame[2] != RadioAddress || frame[3] != 0xE0)
                    throw new InvalidDataException("Unexpected native CI-V controller or radio address.");
                byte[] data = IsIc705 ? _ic705.Apply(frame[4..^1]) : _catState.Apply(frame[4..^1]);
                byte[] response = [0xFE, 0xFE, 0xE0, RadioAddress, .. data, 0xFD];
                sequence++;
                byte[] reply = IcomLanCivPacketCodec.Encode(response, CivSid, local, sequence);
                BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(6), sequence);
                if (frame.AsSpan(4, frame.Length - 5).SequenceEqual(new byte[] { 0x1C, 0, 1 }))
                {
                    if (Interlocked.Exchange(ref _dropNextPttOnAck, 0) != 0) continue;
                    int delay = Interlocked.Exchange(ref _nextPttOnAckDelayMs, 0);
                    if (delay > 0) await Task.Delay(delay, lifetime.Token);
                }
                await _civ.SendAsync(reply, peer, lifetime.Token);
            }
        }
        catch (OperationCanceledException) when (_nativeCatDone.IsCancellationRequested)
        {
            Console.WriteLine("PASS: simulated native CAT command sequence completed.");
        }
    }
}
