using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.SignalBus;

namespace SkyRoof.Remote.Dsp;

public sealed partial class NativeDigitalLiveReceiver : IAsyncDisposable
{
    private sealed record Work(long Generation, NativeDigitalGeometry Geometry, NativeDigitalRxConfiguration Config,
        Q65Slot? Slot, SignalFrame? Frame);
    private readonly object gate = new();
    private readonly int channels;
    private readonly NamedSignalRing results;
    private readonly Channel<Work> queue = Channel.CreateBounded<Work>(new BoundedChannelOptions(128)
        { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Task worker;
    private NativeDigitalRxConfiguration config = new();
    private NativeDigitalGeometry? geometry;
    private Q65SlotAssembler? assembler;
    private long generation;
    private static readonly JsonSerializerOptions jsonOptions = new(JsonSerializerDefaults.Web);

    public NativeDigitalLiveReceiver(int channels)
    {
        this.channels = channels;
        results = new NamedSignalRing(Environment.GetEnvironmentVariable("SKYROOF_NATIVE_DIGITAL_RESULTS_BUS") ??
            "skyroof-native-digital-results", 64, 32768, NewEpoch());
        worker = Task.Run(DecodeAsync);
        Publish(new { state = "disabled" });
    }

    public NativeDigitalRxConfiguration Configure(NativeDigitalRxConfiguration request)
    {
        var next = request.Clone();
        next.Mode = next.Mode.ToUpperInvariant();
        NativeDigitalGeometry? g = next.Enabled ? NativeDigitalCodec.Geometry(next.Mode, next.PeriodSeconds) : null;
        if (g is not null)
        {
            next.PeriodSeconds = g.Seconds;
            if (g.Mode == 20)
            {
                using var probe = new NativeMskReceiver(next.RxHz, next.ToleranceHz);
            }
            else { using var probe = new NativeDigitalSlotDecoder(g); }
        }
        lock (gate)
        {
            config = next;
            geometry = g;
            assembler = g is not null && g.Mode != 20 ? new Q65SlotAssembler(g.Seconds) : null;
            generation++;
            results.ResetEpoch(NewEpoch());
            Publish(new { state = next.Enabled ? "receiving" : "disabled", mode = next.Mode, config = next });
            return next.Clone();
        }
    }

    public void Accept(SignalFrame frame)
    {
        lock (gate)
        {
            if (geometry is not { } g) return;
            if (assembler is not { } slots)
            {
                queue.Writer.TryWrite(new Work(generation, g, config, null, frame));
                return;
            }
            if (slots.IsDiscontinuous(frame)) generation++;
            DateTimeOffset first = DateTimeOffset.UtcNow - Stopwatch.GetElapsedTime(frame.MonotonicTimestampTicks)
                - TimeSpan.FromSeconds(frame.SampleCount / 48000.0);
            void Enqueue(Q65Slot slot) => queue.Writer.TryWrite(new Work(generation, g, config, slot, null));
            slots.Accept(frame, channels, first, Enqueue, g.Mode == 0 ? Enqueue : null);
        }
    }

    private void Publish(object value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, jsonOptions);
        if (bytes.Length <= results.MaxPayloadBytes)
            results.Publish(0, Stopwatch.GetTimestamp(), 48000, 1, bytes);
    }

    private static ulong NewEpoch() => (ulong)RandomNumberGenerator.GetInt32(1, int.MaxValue);

    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        try { await worker; } finally { results.Dispose(); }
    }
}
