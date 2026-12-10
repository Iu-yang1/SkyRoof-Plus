using System.Threading.Channels;
using System.Buffers;
using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Ipc;
using VE3NEA;

namespace SkyRoof;

internal sealed class LocalQ65Receive : IDisposable
{
    private const int Rate = 48000;
    private readonly Q65Geometry geometry;
    private Q65RxConfiguration config;
    private readonly Channel<(long Slot, short[] Pcm, long Epoch)> pending;
    private long capturedSlots, droppedSlots, droppedSpectrumFrames, discontinuities;
    internal long CapturedSlots => Interlocked.Read(ref capturedSlots);
    internal long DroppedSlots => Interlocked.Read(ref droppedSlots);
    internal long DroppedSpectrumFrames => Interlocked.Read(ref droppedSpectrumFrames);
    internal long Discontinuities => Interlocked.Read(ref discontinuities);
    private readonly Channel<(long Slot, Q65Decode[] Rows)> decoded = Channel.CreateBounded<(long, Q65Decode[])>(
        new BoundedChannelOptions(4) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();
    private readonly Action<long, Q65Decode[]> results;
    private readonly Action<Q65Status> status;
    private readonly Action<Q65SpectrumFrame> spectrum;
    private readonly float[] fftInput = new float[32768];
    private int fftCount;
    private readonly object configurationGate = new();
    private long averageEpoch;
    internal long AverageEpoch => Interlocked.Read(ref averageEpoch);
    private readonly Channel<(float[] Buffer, long EndSample)> fftPending = Channel.CreateBounded<(float[], long)>(new BoundedChannelOptions(2)
    { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly Task fftWorker;
    private sealed record CapturedSlot(long Slot, short[] Pcm);
    private CapturedSlot? lastCapture;
    private int redecoding;
    private float audioLevel = -120;
    private (long Slot, Q65Decode[] Rows)? lookahead;
    internal float AudioLevel => Volatile.Read(ref audioLevel);
    private long nextSample = -1;
    private short[]? slot;
    private volatile bool disposed;
    private readonly Task worker;

    public LocalQ65Receive(Q65Geometry geometry, Q65RxConfiguration config,
        Action<long, Q65Decode[]> results, Action<Q65Status> status, Action<Q65SpectrumFrame> spectrum)
    {
        pending = Channel.CreateBounded<(long, short[], long)>(new BoundedChannelOptions(2)
        { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest },
            _ => Interlocked.Increment(ref droppedSlots));
        this.geometry = geometry;
        this.config = config.Clone();
        this.results = results;
        this.status = status;
        this.spectrum = spectrum;
        worker = Task.Run(DecodeLoopAsync);
        fftWorker = Task.Run(SpectrumLoopAsync);
    }

    public void Push(DataEventArgs<float> e) => PushPcm(e.Data.AsSpan(0, e.Count), e.Utc);

    internal void PushPcm(ReadOnlySpan<float> samples, DateTime utc, bool discontinuity = false)
    {
        lock (gate)
        {
            if (disposed || samples.IsEmpty) return;
            // The legacy AF timestamp is the end of the delivered block.
            long ticks = utc.Ticks - DateTime.UnixEpoch.Ticks;
            long end = ticks / TimeSpan.TicksPerSecond * Rate +
                ticks % TimeSpan.TicksPerSecond * Rate / TimeSpan.TicksPerSecond;
            long first = end - samples.Length;
            if (discontinuity || nextSample < 0 || Math.Abs(first - nextSample) > Rate / 4)
            {
                if (nextSample >= 0)
                {
                    Interlocked.Increment(ref discontinuities);
                    ClearAverage();
                }
                nextSample = first;
                slot = null;
                fftCount = 0;
            }
            int length = geometry.Seconds * Rate;
            foreach (float sample in samples)
            {
                int offset = (int)(nextSample % length);
                if (offset == 0) slot = new short[length];
                float value = float.IsFinite(sample) ? sample : 0;
                if (slot != null)
                {
                    slot[offset] = (short)Math.Clamp(Math.Round(value * 32768), -32768, 32767);
                    if (offset == length - 1)
                    {
                        long id = nextSample / length;
                        Volatile.Write(ref lastCapture, new CapturedSlot(id, slot));
                        Interlocked.Increment(ref capturedSlots);
                        pending.Writer.TryWrite((id, slot, AverageEpoch));
                        slot = null;
                    }
                }
                fftInput[fftCount++] = value;
                if (fftCount == fftInput.Length)
                {
                    // The display queue is independent of the slot PCM queue.
                    // If display is slow, drop only a display frame, not PCM.
                    var frame = ArrayPool<float>.Shared.Rent(fftInput.Length);
                    fftInput.CopyTo(frame, 0);
                    if (!fftPending.Writer.TryWrite((frame, nextSample + 1)))
                    {
                        Interlocked.Increment(ref droppedSpectrumFrames);
                        ArrayPool<float>.Shared.Return(frame);
                    }
                    fftCount = 0;
                }
                nextSample++;
            }
        }
    }

    internal void UpdateConfiguration(Q65RxConfiguration value)
    {
        lock (configurationGate)
        {
            var old = config;
            if (old.MyCall != value.MyCall || old.HisCall != value.HisCall || old.HisGrid != value.HisGrid ||
                old.Averaging != value.Averaging || old.ApMode != value.ApMode || old.EmeDelay != value.EmeDelay)
                Interlocked.Increment(ref averageEpoch);
            Volatile.Write(ref config, value.Clone());
        }
    }

    internal void ClearAverage() => Interlocked.Increment(ref averageEpoch);

    private (Q65RxConfiguration Config, long Epoch) DecodeConfiguration()
    {
        lock (configurationGate) return (config, AverageEpoch);
    }

    internal Q65Decode[] CurrentRows(Q65Decode[] rows) =>
        rows.Where(row => !row.Averaged || row.AverageEpoch == AverageEpoch).ToArray();

    internal async Task RedecodeAsync()
    {
        var capture = Volatile.Read(ref lastCapture);
        if (capture == null || Interlocked.Exchange(ref redecoding, 1) != 0) return;
        try
        {
            var settings = Volatile.Read(ref config).Clone();
            settings.Averaging = false;
            var rows = await Task.Run(() =>
            {
                using var retry = new Q65Decoder(geometry, settings);
                return retry.Decode(capture.Pcm, capture.Slot, Rate);
            });
            // A manual retry does not advance the live QSO or average history.
            if (!disposed) results(capture.Slot, rows.Select(row => row with { ManualRetry = true }).ToArray());
        }
        finally { Volatile.Write(ref redecoding, 0); }
    }

    private static double SumSquares(ReadOnlySpan<float> values)
    {
        double sum = 0;
        foreach (float value in values) sum += value * value;
        return sum;
    }

    private async Task SpectrumLoopAsync()
    {
        var analyzer = new Q65AfSpectrum.Analyzer(fftInput.Length);
        try
        {
            await foreach (var entry in fftPending.Reader.ReadAllAsync(stop.Token))
            {
                var frame = entry.Buffer;
                try
                {
                    double sum = SumSquares(frame.AsSpan(0, fftInput.Length));
                    Volatile.Write(ref audioLevel, (float)(10 * Math.Log10(Math.Max(1e-12, sum / fftInput.Length))));
                    long ticks = entry.EndSample / Rate * TimeSpan.TicksPerSecond +
                        entry.EndSample % Rate * TimeSpan.TicksPerSecond / Rate;
                    var utc = DateTimeOffset.UnixEpoch.AddTicks(ticks);
                    spectrum(new Q65SpectrumFrame(utc, utc.AddTicks(-1).ToUnixTimeSeconds() / geometry.Seconds, analyzer.Measure(frame)));
                }
                finally { ArrayPool<float>.Shared.Return(frame); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            while (fftPending.Reader.TryRead(out var frame)) ArrayPool<float>.Shared.Return(frame.Buffer);
        }
    }

    private async Task DecodeLoopAsync()
    {
        Q65Decoder? single = null;
        var average = new Q65Decoder?[2];
        var applied = new Q65RxConfiguration?[2];
        var history = new[] { new Q65AverageSequence(), new Q65AverageSequence() };
        Q65RxConfiguration? previous = null;
        void Reset(int parity)
        {
            average[parity]?.Dispose();
            average[parity] = null;
            applied[parity] = null;

        }
        try
        {
            await foreach (var entry in pending.Reader.ReadAllAsync(stop.Token))
            {
                var (current, epoch) = DecodeConfiguration();
                var singleConfig = current.Clone(); singleConfig.Averaging = false;
                if (single == null) single = new Q65Decoder(geometry, singleConfig);
                else if (!current.Equals(previous)) single.UpdateConfiguration(singleConfig);
                if (!current.Averaging) { Reset(0); Reset(1); }
                int parity = (int)(entry.Slot & 1);
                // Native MultiPeriod requires consecutive indices; map same-parity
                // UTC slots to consecutive indices without mixing opposite slots.
                int periods = 0;
                if (current.Averaging && entry.Epoch == epoch)
                {
                    var next = history[parity].Next(entry.Slot, epoch);
                    periods = next.Periods;
                    if (next.Reset) Reset(parity);
                    var cfg = current.Clone(); cfg.Averaging = true;
                    if (average[parity] is { } existing)
                    {
                        if (!cfg.Equals(applied[parity])) existing.UpdateConfiguration(cfg);
                    }
                    else average[parity] = new Q65Decoder(geometry, cfg);
                    applied[parity] = cfg;
                }
                status(new("DecodingSlot", DateTimeOffset.FromUnixTimeSeconds(entry.Slot * geometry.Seconds).ToString("HH:mm:ss")));
                var rows = single.Decode(entry.Pcm, entry.Slot, Rate);
                if (periods > 0 && average[parity] is { } avg)
                {
                    var extra = avg.Decode(entry.Pcm, entry.Slot / 2, Rate);
                    if (epoch != AverageEpoch) extra = [];
                    // A first-period MultiPeriod result has not accumulated
                    // multiple periods. Preserve distinct results as single.
                    if (periods > 1)
                        rows = rows.Concat(extra.Select(row => row with { Averaged = true, AverageEpoch = epoch })).ToArray();
                    else
                        rows = rows.Concat(extra.Where(row => !rows.Any(r =>
                            r.Text == row.Text && Math.Abs(r.FrequencyHz - row.FrequencyHz) <= 4))).ToArray();
                }
                if (!stop.IsCancellationRequested)
                {
                    decoded.Writer.TryWrite((entry.Slot, rows));
                    results(entry.Slot, rows);
                }
                previous = current;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { status(new("RxError", ex.Message)); decoded.Writer.TryComplete(ex); }
        finally { single?.Dispose(); Reset(0); Reset(1); decoded.Writer.TryComplete(); }
    }

    public bool IsActive => !worker.IsCompleted;

    public async Task<Q65Decode[]?> WaitForSlotAsync(long expected, CancellationToken token)
    {
        var deadline = DateTimeOffset.FromUnixTimeSeconds(checked((expected + 1) * geometry.Seconds))
            .AddSeconds(Math.Max(15, geometry.Seconds / 2));
        var remaining = deadline - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(remaining);
        try
        {
            while (true)
            {
                var result = lookahead ?? await decoded.Reader.ReadAsync(timeout.Token);
                lookahead = null;
                if (result.Slot < expected) continue;
                if (result.Slot > expected) { lookahead = result; return null; }
                return CurrentRows(result.Rows).GroupBy(row => row.Text)
                    .Select(group => group.OrderByDescending(row => row.SnrDb).First()).ToArray();
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            stop.Cancel();
            pending.Writer.TryComplete();
            fftPending.Writer.TryComplete();
        }
        _ = Task.WhenAll(worker, fftWorker).ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }
}
