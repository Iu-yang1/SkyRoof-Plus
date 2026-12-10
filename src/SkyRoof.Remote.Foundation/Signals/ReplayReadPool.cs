namespace SkyRoof.Remote.Foundation.Signals;

public interface IReplayReadMetrics
{
    long SourceReadSamples { get; }
    long CacheHitSamples { get; }
}

/// <summary>Concurrent independent cursors backed by one seekable source and
/// bounded LRU blocks. Lockstep channels read each block once. A paused/lagging
/// channel can reread evicted blocks without stalling another channel.</summary>
public sealed class ReplayReadPool : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Shared> _sources = new(StringComparer.Ordinal);
    private readonly int _capacity;
    private bool _disposed;

    public ReplayReadPool(int cachedBlocks = 256)
    {
        if (cachedBlocks <= 0) throw new ArgumentOutOfRangeException(nameof(cachedBlocks));
        _capacity = cachedBlocks;
    }

    public IReplayIqSource Acquire(string key, Func<IReplayIqSource> open)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_sources.TryGetValue(key, out var source))
                _sources.Add(key, source = new Shared(open(), _capacity));
            source.References++;
            return new Cursor(this, key, source);
        }
    }

    private void Release(string key, Shared source)
    {
        lock (_sync)
        {
            if (--source.References != 0) return;
            _sources.Remove(key);
            source.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            // Existing leases own the source until the last consumer finishes.
        }
    }

    private sealed class Shared(IReplayIqSource source, int capacity) : IDisposable
    {
        private const int BlockSamples = 4096;
        private readonly object _sync = new();
        private readonly Dictionary<long, LinkedListNode<Block>> _cache = new();
        private readonly LinkedList<Block> _lru = new();
        internal int References;
        internal ReplayIqFormat Format => source.Format;
        internal ReplayRecordingMetadata Metadata => source.Metadata;
        internal long SampleCount => source.SampleCount;

        internal int Read(long position, Span<float> destination, out long physical, out long cached)
        {
            physical = cached = 0;
            int total = 0;
            lock (_sync)
            {
                while (position < SampleCount && !destination.IsEmpty)
                {
                    long first = position / BlockSamples * BlockSamples;
                    var block = GetBlock(first, out bool hit);
                    int offset = (int)(position - first);
                    int count = Math.Min(destination.Length / 2, block.Length - offset);
                    block.Data.AsSpan(offset * 2, count * 2).CopyTo(destination);
                    if (hit) cached += count; else physical += block.Length;
                    total += count;
                    position += count;
                    destination = destination[(count * 2)..];
                }
            }
            return total;
        }

        private Block GetBlock(long first, out bool hit)
        {
            if (_cache.TryGetValue(first, out var node))
            {
                hit = true;
                _lru.Remove(node); _lru.AddFirst(node);
                return node.Value;
            }
            hit = false;
            int size = (int)Math.Min(BlockSamples, SampleCount - first);
            float[] data;
            if (_cache.Count == capacity && _lru.Last is { } last)
            {
                data = last.Value.Data;
                _cache.Remove(last.Value.First);
                _lru.RemoveLast();
            }
            else data = new float[BlockSamples * 2];
            source.Seek(first);
            int filled = 0;
            while (filled < size)
            {
                int read = source.Read(data.AsSpan(filled * 2, (size - filled) * 2));
                if (read <= 0) throw new EndOfStreamException("Recording changed during shared read.");
                filled += read;
            }
            var block = new Block(first, size, data);
            _cache.Add(first, _lru.AddFirst(block));
            return block;
        }

        public void Dispose() => source.Dispose();
        private sealed record Block(long First, int Length, float[] Data);
    }

    private sealed class Cursor(ReplayReadPool owner, string key, Shared source) : IReplayIqSource, IReplayReadMetrics
    {
        private bool _disposed;
        private long _physical, _cached;
        public ReplayIqFormat Format => source.Format;
        public ReplayRecordingMetadata Metadata => source.Metadata;
        public long SampleCount => source.SampleCount;
        public long Position { get; private set; }
        public long SourceReadSamples => Interlocked.Read(ref _physical);
        public long CacheHitSamples => Interlocked.Read(ref _cached);

        public void Seek(long sample)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (sample < 0 || sample > SampleCount) throw new ArgumentOutOfRangeException(nameof(sample));
            Position = sample;
        }

        public int Read(Span<float> destination)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if ((destination.Length & 1) != 0) throw new ArgumentException("Expected IQ pairs.");
            int count = source.Read(Position, destination, out long physical, out long cached);
            Position += count;
            Interlocked.Add(ref _physical, physical);
            Interlocked.Add(ref _cached, cached);
            return count;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            owner.Release(key, source);
        }
    }
}
