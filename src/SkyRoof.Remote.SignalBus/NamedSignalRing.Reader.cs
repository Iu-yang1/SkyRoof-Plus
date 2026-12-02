namespace SkyRoof.Remote.SignalBus;

public sealed partial class NamedSignalRing
{
    public bool TryReadNext(SignalCursor cursor, out SignalFrame? frame)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (_v2) return TryReadV2(cursor, out frame);
        SignalFrame? result = null;
        bool available = Locked(() =>
        {
            ValidateHeader();
            return TryReadLocked(cursor, _view.ReadUInt64(8), _view.ReadInt64(16), out result);
        });
        frame = result;
        return available;
    }

    // Reuse caller storage and amortize kernel mutex acquisition without
    // altering the SBS1 layout or producer commit protocol.
    public int ReadBatch(SignalCursor cursor, Span<SignalFrame?> destination)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (destination.Length == 0) return 0;
        if (_v2) return ReadBatchV2(cursor, destination);
        Acquire();
        try
        {
            ValidateHeader();
            ulong epoch = _view.ReadUInt64(8);
            long latest = _view.ReadInt64(16);
            int count = 0;
            while (count < destination.Length && TryReadLocked(cursor, epoch, latest, out var frame))
                destination[count++] = frame;
            return count;
        }
        finally { _mutex.ReleaseMutex(); }
    }

    private bool TryReadLocked(SignalCursor cursor, ulong epoch, long latest, out SignalFrame? frame)
    {
        frame = null;
        if (!cursor.Initialized || cursor.StreamEpoch != epoch)
        {
            cursor.StreamEpoch = epoch;
            cursor.NextSequence = 0;
            cursor.Initialized = true;
        }
        if (latest < cursor.NextSequence) return false;
        var oldestAvailable = Math.Max(0, latest - _slots + 1);
        if (cursor.NextSequence < oldestAvailable)
        {
            cursor.LostFrames += oldestAvailable - cursor.NextSequence;
            cursor.NextSequence = oldestAvailable;
        }
        var start = SlotStart(cursor.NextSequence);
        var sequence = _view.ReadInt64(start);
        // A producer may die during wraparound before publishing latest.
        // Skip only the overwritten oldest slot, never deliver torn bytes.
        if (cursor.NextSequence == oldestAvailable && latest >= _slots - 1 &&
            (sequence == -1 || (sequence > latest && sequence - cursor.NextSequence == _slots)))
        {
            cursor.LostFrames++;
            cursor.NextSequence++;
            if (cursor.NextSequence > latest) return false;
            start = SlotStart(cursor.NextSequence);
            sequence = _view.ReadInt64(start);
        }
        if (sequence != cursor.NextSequence || _view.ReadUInt64(start + 8) != epoch)
            throw new InvalidDataException("Signal frame sequence or epoch mismatch.");
        var bytes = _view.ReadInt32(start + 40);
        if (bytes < 0 || bytes > _payloadCapacity)
            throw new InvalidDataException("Corrupt signal frame size.");
        var payload = new byte[bytes];
        _view.ReadArray(start + 48, payload, 0, bytes);
        frame = new SignalFrame(sequence, epoch, _view.ReadUInt64(start + 16),
            _view.ReadInt64(start + 24), _view.ReadInt32(start + 32),
            _view.ReadInt32(start + 36), payload);
        cursor.NextSequence++;
        return true;
        }
}
