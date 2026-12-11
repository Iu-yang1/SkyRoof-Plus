using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Ipc;
using VE3NEA;

namespace SkyRoof;

// One owner for the desktop Q65 audio input, receiver, display spectrum and
// active TX cancellation. Lifecycle methods are called on the UI thread;
// PCM and spectrum publication may come from worker threads.
internal sealed class Q65ConsoleSession
{
    private InputSoundcard<float>? input;
    private LocalQ65Receive? receiver;
    internal const string NativeLanDeviceId = "@icom-lan-af";
    private bool sdr, nativeLan;
    private long spectrumGeneration;
    private readonly object spectrumGate = new();
    private readonly Queue<Q65SpectrumFrame> spectrumHistory = new();
    private CancellationTokenSource? transmission;
    private volatile bool automaticExchange;
    internal bool AutomaticRequired => automaticExchange;

    internal LocalQ65Receive? Receiver => Volatile.Read(ref receiver);
    internal Q65ConsoleState State => new(Receiver?.IsActive == true,
        transmission != null, automaticExchange);

    internal void StartReceive(Q65Geometry geometry, Q65RxConfiguration configuration,
        string deviceId, Action<long, Q65Decode[]> results, Action<Q65Status> status)
    {
        long generation;
        lock (spectrumGate) generation = ++spectrumGeneration;
        Volatile.Write(ref sdr, deviceId.Length == 0);
        Volatile.Write(ref nativeLan, deviceId == NativeLanDeviceId);
        receiver = new LocalQ65Receive(geometry, configuration, results, status,
            frame => PublishSpectrum(generation, frame));
        if (deviceId.Length == 0 || deviceId == NativeLanDeviceId) return;
        input = new InputSoundcard<float>(deviceId, 48000);
        var source = receiver;
        input.SamplesAvailable += (_, e) => source.Push(e);
        input.Enabled = true;
        if (!input.IsRunning) throw new IOException("RX soundcard could not start.");
    }

    internal void PushSdr(DataEventArgs<float> samples)
    {
        if (Volatile.Read(ref sdr)) Receiver?.Push(samples);
    }

    internal void PushNativeLan(DataEventArgs<float> samples, bool discontinuity)
    {
        if (Volatile.Read(ref nativeLan)) Receiver?.PushPcm(samples.Data.AsSpan(0, samples.Count), samples.Utc, discontinuity);
    }

    private void PublishSpectrum(long generation, Q65SpectrumFrame frame)
    {
        lock (spectrumGate)
        {
            if (generation != spectrumGeneration) return;
            spectrumHistory.Enqueue(frame);
            while (spectrumHistory.Count > 256) spectrumHistory.Dequeue();
        }
    }

    internal Q65SpectrumFrame[] SpectrumHistory(DateTimeOffset? after = null)
    {
        lock (spectrumGate) return spectrumHistory.Where(frame => after == null || frame.Utc > after.Value).ToArray();
    }

    internal void StopReceive()
    {
        if (automaticExchange) CancelTransmission();
        lock (spectrumGate) spectrumGeneration++;
        Volatile.Write(ref sdr, false);
        Volatile.Write(ref nativeLan, false);
        Interlocked.Exchange(ref receiver, null)?.Dispose();
        input?.Dispose();
        input = null;
    }

    internal CancellationTokenSource BeginTransmission(bool automatic)
    {
        if (transmission != null)
            throw new InvalidOperationException("Q65 transmission already active.");
        transmission = new CancellationTokenSource();
        automaticExchange = automatic;
        return transmission;
    }

    internal void TakeManualControl() => automaticExchange = false;
    internal void TakeAutomaticControl()
    {
        if (transmission == null) throw new InvalidOperationException("No active TX authorization.");
        automaticExchange = true;
    }

    internal void CancelTransmission() => transmission?.Cancel();

    internal void EndTransmission(CancellationTokenSource completed)
    {
        if (!ReferenceEquals(transmission, completed)) return;
        transmission = null;
        automaticExchange = false;
        completed.Dispose();
    }
}
