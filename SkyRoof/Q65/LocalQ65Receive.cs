using System.Threading.Channels;
using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Ipc;
using VE3NEA;

namespace SkyRoof;

internal sealed class LocalQ65Receive : IDisposable
{
    private const int Rate = 48000;
    private readonly Q65Geometry geometry;
    private readonly Q65RxConfiguration config;
    private readonly Channel<(long Slot, short[] Pcm)> pending = Channel.CreateBounded<(long, short[])>(
        new BoundedChannelOptions(2) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Channel<(long Slot, Q65Decode[] Rows)> decoded = Channel.CreateBounded<(long, Q65Decode[])>(
        new BoundedChannelOptions(4) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();
    private readonly Action<long, Q65Decode[]> results;
    private readonly Action<string> status;
    private readonly Action<float[]> spectrum;
    private readonly float[] fftInput = new float[32768];
    private int fftCount;
    private long nextSample = -1;
    private short[]? slot;
    private bool disposed;
    private readonly Task worker;

    public LocalQ65Receive(Q65Geometry geometry, Q65RxConfiguration config,
        Action<long, Q65Decode[]> results, Action<string> status, Action<float[]> spectrum)
    {
        this.geometry = geometry;
        this.config = config;
        this.results = results;
        this.status = status;
        this.spectrum = spectrum;
        worker = Task.Run(DecodeLoopAsync);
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
                        pending.Writer.TryWrite((nextSample / length, slot));
                        slot = null;
                    }
                }
                fftInput[fftCount++] = value;
                if (fftCount == fftInput.Length)
                {
                    spectrum(Q65AfSpectrum.Measure(fftInput));
                    fftCount = 0;
                }
                nextSample++;
            }
        }
    }

    private async Task DecodeLoopAsync()
    {
        Q65Decoder? decoder = null;
        long lastSlot = -2;
        try
        {
            await foreach (var entry in pending.Reader.ReadAllAsync(stop.Token))
            {
                if (decoder == null || entry.Slot != lastSlot + 1)
                {
                    decoder?.Dispose();
                    decoder = new Q65Decoder(geometry, config);
                }
                status($"Decoding UTC slot {entry.Slot}");
                var rows = decoder.Decode(entry.Pcm, entry.Slot, Rate);
                if (!stop.IsCancellationRequested)
                {
                    decoded.Writer.TryWrite((entry.Slot, rows));
                    results(entry.Slot, rows);
                }
                lastSlot = entry.Slot;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { status("RX: " + ex.Message); decoded.Writer.TryComplete(ex); }
        finally { decoder?.Dispose(); decoded.Writer.TryComplete(); }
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
                var result = await decoded.Reader.ReadAsync(timeout.Token);
                if (result.Slot < expected) continue;
                return result.Slot == expected ? result.Rows : null;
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
        }
        _ = worker.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }
}
