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
    private readonly Channel<(long Slot, short[] Pcm)> pending = Channel.CreateBounded<(long, short[])>(
        new BoundedChannelOptions(2) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Channel<(long Slot, Q65Decode[] Rows)> decoded = Channel.CreateBounded<(long, Q65Decode[])>(
        new BoundedChannelOptions(4) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();
    private readonly Action<long, Q65Decode[]> results;
    private readonly Action<string> status;
    private readonly Action<Q65SpectrumFrame> spectrum;
    private readonly float[] fftInput = new float[32768];
    private int fftCount;
    private int clearAverage;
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
        Action<long, Q65Decode[]> results, Action<string> status, Action<Q65SpectrumFrame> spectrum)
    {
        this.geometry = geometry;
        this.config = config.Clone();
        this.results = results;
        this.status = status;
        this.spectrum = spectrum;
        worker = Task.Run(DecodeLoopAsync);
        fftWorker = Task.Run(SpectrumLoopAsync);
    }

    public void Push(DataEventArgs<float> e)
    {
        lock (gate)
        {
            if (disposed || e.Count <= 0) return;
            // The legacy AF timestamp is the end of the delivered block.
            long ticks = e.Utc.Ticks - DateTime.UnixEpoch.Ticks;
            long end = ticks / TimeSpan.TicksPerSecond * Rate +
                ticks % TimeSpan.TicksPerSecond * Rate / TimeSpan.TicksPerSecond;
            long first = end - e.Count;
            if (nextSample < 0 || Math.Abs(first - nextSample) > Rate / 4)
            {
                nextSample = first;
                slot = null;
                fftCount = 0;
            }
            int length = geometry.Seconds * Rate;
            foreach (float sample in e.Data.AsSpan(0, e.Count))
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
                        pending.Writer.TryWrite((id, slot));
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
                    if (!fftPending.Writer.TryWrite((frame, nextSample + 1))) ArrayPool<float>.Shared.Return(frame);
                    fftCount = 0;
                }
                nextSample++;
            }
        }
    }

    internal void UpdateConfiguration(Q65RxConfiguration value)
    {
        Volatile.Write(ref config, value.Clone());
    }

    internal void ClearAverage() => Interlocked.Exchange(ref clearAverage, 1);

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
            if (!disposed) results(capture.Slot, rows);
        }
        finally { Volatile.Write(ref redecoding, 0); }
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
                    double sum = 0;
                    for (int n = 0; n < fftInput.Length; n++) sum += frame[n] * frame[n];
                    Volatile.Write(ref audioLevel, (float)(10 * Math.Log10(Math.Max(1e-12, sum / fftInput.Length))));
                    long ticks = entry.EndSample / Rate * TimeSpan.TicksPerSecond +
                        entry.EndSample % Rate * TimeSpan.TicksPerSecond / Rate;
                    var utc = DateTimeOffset.UnixEpoch.AddTicks(ticks);
                    spectrum(new Q65SpectrumFrame(utc, utc.ToUnixTimeSeconds() / geometry.Seconds, analyzer.Measure(frame)));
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
        Q65Decoder? single = null, average = null;
        Q65RxConfiguration? previous = null;
        long lastSlot = -2;
        try
        {
            await foreach (var entry in pending.Reader.ReadAllAsync(stop.Token))
            {
                var current = Volatile.Read(ref config);
                bool gap = entry.Slot != lastSlot + 1;
                var singleConfig = current.Clone(); singleConfig.Averaging = false;
                if (single == null)
                    single = new Q65Decoder(geometry, singleConfig);
                else if (!current.Equals(previous))
                    single.UpdateConfiguration(singleConfig);

                // Native Q65 with AVG uses MultiPeriod::step; without AVG it
                // takes a separate DecodeRequest path. Keep separate handles
                // rather than misclassifying all rows when AVG is selected.
                bool clear = Interlocked.Exchange(ref clearAverage, 0) != 0;
                bool changedPeer = previous != null && (previous.MyCall != current.MyCall ||
                    previous.HisCall != current.HisCall || previous.HisGrid != current.HisGrid);
                if (gap || clear || changedPeer || !current.Averaging)
                {
                    average?.Dispose(); average = null;
                }
                if (current.Averaging)
                {
                    var averageConfig = current.Clone(); averageConfig.Averaging = true;
                    if (average == null) average = new Q65Decoder(geometry, averageConfig);
                    else if (!current.Equals(previous)) average.UpdateConfiguration(averageConfig);
                }
                status($"Decoding UTC slot {entry.Slot}");
                var rows = single.Decode(entry.Pcm, entry.Slot, Rate);
                if (average != null)
                    rows = rows.Concat(average.Decode(entry.Pcm, entry.Slot, Rate)
                        .Select(row => row with { Averaged = true })).ToArray();
                if (!stop.IsCancellationRequested)
                {
                    // Same message from both paths must not advance a QSO twice.
                    decoded.Writer.TryWrite((entry.Slot, rows.GroupBy(row => row.Text)
                        .Select(group => group.OrderByDescending(row => row.SnrDb).First()).ToArray()));
                    results(entry.Slot, rows);
                }
                previous = current;
                lastSlot = entry.Slot;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { status("RX: " + ex.Message); decoded.Writer.TryComplete(ex); }
        finally { single?.Dispose(); average?.Dispose(); decoded.Writer.TryComplete(); }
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
                return result.Rows;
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
