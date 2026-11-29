using System.Threading;

namespace SkyRoof.Remote.SignalBus;

public sealed partial class NamedSignalRing
{
    private bool TryReadV2(SignalCursor cursor, out SignalFrame? frame)
    {
        frame = null;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if (!TryHeaderV2(out var header)) return false;
            InitializeCursorV2(cursor, header);
            if (cursor.NextSequence > header.Latest) return false;
            long oldest = Math.Max(0, header.Latest - _slots + 1);
            if (cursor.NextSequence < oldest)
            {
                cursor.LostFrames += oldest - cursor.NextSequence;
                cursor.NextSequence = oldest;
            }
            long expected = cursor.NextSequence, slot = SlotStart(expected);
            long marker = ReadAtomic(slot);
            if (marker != expected)
            {
                if (TrySkipOverwriteV2(cursor, header, oldest, marker)) continue;
                // A writer may have advanced the ring since the header snapshot.
                // Retry a bounded number of times rather than block a real-time reader.
                continue;
            }
            if (!TryCopyV2(header, slot, expected, out frame)) continue;
            cursor.NextSequence++;
            return true;
        }
        return false;
    }

    private static void InitializeCursorV2(SignalCursor cursor, HeaderV2 header)
    {
        if (cursor.Initialized && cursor.Generation == header.Stamp && cursor.StreamEpoch == header.Epoch) return;
        cursor.Initialized = true;
        cursor.Generation = header.Stamp;
        cursor.StreamEpoch = header.Epoch;
        cursor.NextSequence = 0;
    }

    private bool TrySkipOverwriteV2(SignalCursor cursor, HeaderV2 header, long oldest, long marker)
    {
        if (cursor.NextSequence != oldest || header.Latest < _slots - 1 || ReadAtomic(StampOffset) != header.Stamp)
            return false;
        // A producer interrupted before publishing latest can destroy only
        // the oldest retained slot. Never read its partially overwritten bytes.
        if (marker != -1 && marker - cursor.NextSequence != _slots) return false;
        cursor.LostFrames++;
        cursor.NextSequence++;
        return true;
    }

    private bool TryCopyV2(HeaderV2 header, long slot, long expected, out SignalFrame? frame)
    {
        frame = null;
        ulong epoch = _view.ReadUInt64(slot + 8);
        ulong firstSample = _view.ReadUInt64(slot + 16);
        long timestamp = _view.ReadInt64(slot + 24);
        int rate = _view.ReadInt32(slot + 32), count = _view.ReadInt32(slot + 36);
        int bytes = _view.ReadInt32(slot + 40);
        if (bytes < 0 || bytes > _payloadCapacity || rate <= 0 || count <= 0 || epoch != header.Epoch)
        {
            Thread.MemoryBarrier();
            if (ReadAtomic(slot) != expected || ReadAtomic(StampOffset) != header.Stamp) return false;
            throw new InvalidDataException("SBS2 committed frame metadata is invalid.");
        }
        var payload = new byte[bytes];
        _view.ReadArray(slot + FrameHeaderBytes, payload, 0, bytes);
        // Acquire before copying, full barrier before validation. A reader
        // observing a new sequence or epoch discards the copied frame.
        Thread.MemoryBarrier();
        if (ReadAtomic(slot) != expected || ReadAtomic(StampOffset) != header.Stamp) return false;
        frame = new(expected, epoch, firstSample, timestamp, rate, count, payload);
        return true;
    }

    private int ReadBatchV2(SignalCursor cursor, Span<SignalFrame?> destination)
    {
        int count = 0;
        while (count < destination.Length && TryReadV2(cursor, out var frame))
            destination[count++] = frame;
        return count;
    }
}
