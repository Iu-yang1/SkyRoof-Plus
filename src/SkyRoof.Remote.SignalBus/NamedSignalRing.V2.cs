using System.Threading;

namespace SkyRoof.Remote.SignalBus;

public sealed partial class NamedSignalRing
{
    private const uint MagicV2 = 0x32534253;
    private const int StampOffset = 32;
    private unsafe byte* _pointer;
    private bool _pointerAcquired;
    private readonly record struct HeaderV2(long Stamp, ulong Epoch, long Latest);

    private unsafe void OpenV2Pointer()
    {
        byte* address = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref address);
        _pointerAcquired = true;
        _pointer = address + _view.PointerOffset;
    }

    private unsafe void ReleaseV2Pointer()
    {
        if (!_pointerAcquired) return;
        _pointer = null;
        _pointerAcquired = false;
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
    }

    // SBS2 aligns every marker to 8 bytes; 64-bit volatile loads work on
    // read-only mappings. Atomic exchanges are only used by the producer.
    private unsafe long ReadAtomic(long offset) => Volatile.Read(ref *(long*)(_pointer + offset));
    private unsafe void WriteAtomic(long offset, long value) => Interlocked.Exchange(ref *(long*)(_pointer + offset), value);

    private bool TryHeaderV2(out HeaderV2 snapshot)
    {
        snapshot = default;
        long stamp = ReadAtomic(StampOffset);
        if (stamp <= 0 || (stamp & 1) != 0) return false;
        uint magic = _view.ReadUInt32(0);
        int version = _view.ReadInt32(4);
        ulong epoch = unchecked((ulong)ReadAtomic(8));
        long latest = ReadAtomic(16);
        int slots = _view.ReadInt32(24), capacity = _view.ReadInt32(28);
        Thread.MemoryBarrier();
        if (ReadAtomic(StampOffset) != stamp) return false;
        if (magic != MagicV2 || version != 2 || slots != _slots || capacity != _payloadCapacity || epoch == 0 || latest < -1)
            throw new InvalidDataException("Incompatible SBS2 ring geometry.");
        snapshot = new(stamp, epoch, latest);
        return true;
    }

    private ulong ReadEpochV2()
    {
        for (int attempt = 0; attempt < 8; attempt++)
            if (TryHeaderV2(out var header)) return header.Epoch;
        throw new InvalidDataException("SBS2 epoch unavailable during producer initialization.");
    }

    private void ResetV2(ulong epoch)
    {
        Locked(() =>
        {
            long prior = ReadAtomic(StampOffset);
            // A dead producer may leave an odd stamp. The next producer
            // always commits a new even generation, even for the same epoch.
            long odd = checked((prior & ~1L) + 1);
            WriteAtomic(StampOffset, odd);
            _view.Write(0, MagicV2);
            _view.Write(4, 2);
            WriteAtomic(8, unchecked((long)epoch));
            WriteAtomic(16, -1);
            _view.Write(24, _slots);
            _view.Write(28, _payloadCapacity);
            WriteAtomic(StampOffset, odd + 1);
            return true;
        });
    }

    private long PublishV2(ulong firstSampleIndex, long monotonicTicks, int sampleRate, int sampleCount, byte[] payload)
    {
        // Only writers use this mutex. Readers never enter it.
        return Locked(() =>
        {
            if (!TryHeaderV2(out var header)) throw new InvalidDataException("SBS2 producer not initialized.");
            long sequence = checked(header.Latest + 1);
            long slot = SlotStart(sequence);
            WriteAtomic(slot, -1);
            _view.Write(slot + 8, header.Epoch);
            _view.Write(slot + 16, firstSampleIndex);
            _view.Write(slot + 24, monotonicTicks);
            _view.Write(slot + 32, sampleRate);
            _view.Write(slot + 36, sampleCount);
            _view.Write(slot + 40, payload.Length);
            _view.Write(slot + 44, 0);
            _view.WriteArray(slot + FrameHeaderBytes, payload, 0, payload.Length);
            WriteAtomic(slot, sequence);
            WriteAtomic(16, sequence);
            return sequence;
        });
    }
}
