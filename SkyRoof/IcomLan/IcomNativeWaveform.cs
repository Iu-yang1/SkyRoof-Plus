using SkyRoof.Remote.Foundation.Media;

namespace SkyRoof;

// One finite waveform owns the session TX source until RX is confirmed.
// The UDP clock, rather than a voice jitter queue, advances its samples.
internal sealed class IcomNativeWaveform : IDisposable
{
    internal const string DeviceId = "@icom-native-tx";
    private readonly object gate = new();
    private readonly int rate;
    private readonly float[] samples;
    private readonly Func<(double Hz, float Gain)>? tone;
    private double phase;
    private long toneSent;
    private readonly TaskCompletionSource<Exception?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int offset, remainder, pending;
    private bool started, disposed;
    internal Task<Exception?> Completion => completion.Task;
    internal bool IsDisposed { get { lock (gate) return disposed; } }
    internal double PositionSeconds { get { lock (gate) return (double)(tone is null ? offset : toneSent) / rate; } }

    internal IcomNativeWaveform(byte[] pcm, int rate)
    {
        if (pcm.Length == 0 || pcm.Length % 2 != 0)
            throw new ArgumentException("Expected non-empty 48 kHz PCM16 mono.", nameof(pcm));
        this.rate = rate;
        int count = checked((int)Math.Round(pcm.Length / 2.0 * rate / 48000));
        samples = Convert(pcm, rate, count);
    }

    internal IcomNativeWaveform(Func<(double Hz, float Gain)> tone, int rate)
    {
        this.tone = tone;
        this.rate = rate;
        samples = [];
    }

    private static float[] Convert(byte[] pcm, int rate, int count)
    {
        var converter = new IcomLanAudioResampler(rate);
        var result = new float[count];
        int written = 0;
        for (int i = 0; i < pcm.Length; i += 96000)
        {
            var block = converter.Process(pcm.AsSpan(i, Math.Min(96000, pcm.Length - i)), 48000);
            int n = Math.Min(block.Length, count - written);
            block.AsSpan(0, n).CopyTo(result.AsSpan(written));
            written += n;
        }
        var tail = converter.Process(new byte[48], 48000);
        int remaining = count - written;
        if (tail.Length < remaining) throw new InvalidDataException("Incomplete digital waveform resampling.");
        tail.AsSpan(0, remaining).CopyTo(result.AsSpan(written));
        return result;
    }

    internal void Start()
    {
        lock (gate)
        {
            if (disposed || started || completion.Task.IsCompleted)
                throw new InvalidOperationException("Native waveform is no longer available.");
            started = true;
        }
    }

    internal float[] NextFrame()
    {
        lock (gate)
        {
            int n = rate / 50;
            remainder += rate % 50;
            if (remainder >= 50) { n++; remainder -= 50; }
            var frame = new float[n];
            pending = 0;
            if (!started || disposed || completion.Task.IsCompleted) return frame;
            if (tone is not null)
            {
                var (hz, gain) = tone();
                double step = 2 * Math.PI * hz / rate;
                for (int i = 0; i < n; i++)
                {
                    frame[i] = gain * (float)Math.Sin(phase);
                    phase = (phase + step) % (2 * Math.PI);
                }
                pending = n;
                return frame;
            }
            pending = Math.Min(n, samples.Length - offset);
            samples.AsSpan(offset, pending).CopyTo(frame);
            return frame;
        }
    }

    // Advance only after the complete UDP frame has been submitted.
    internal void ConfirmFrame()
    {
        lock (gate)
        {
            if (disposed || completion.Task.IsCompleted) return;
            if (tone is null) offset += pending;
            else toneSent += pending;
            pending = 0;
            if (tone is null && started && offset == samples.Length) completion.TrySetResult(null);
        }
    }

    internal void PttLost()
    {
        lock (gate)
            if (started) completion.TrySetResult(new IOException("Native waveform lost confirmed PTT."));
    }

    internal void Fail(Exception error) => completion.TrySetResult(error);
    internal void Stop() => Fail(new OperationCanceledException("Native waveform stopped."));

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Stop();
        }
    }
}
