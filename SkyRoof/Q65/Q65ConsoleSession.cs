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
    private bool sdr;
    private float[]? latestSpectrum;
    private CancellationTokenSource? transmission;
    private bool automaticExchange;

    internal LocalQ65Receive? Receiver => Volatile.Read(ref receiver);
    internal Q65ConsoleState State => new(Receiver?.IsActive == true,
        transmission != null, automaticExchange);

    internal void StartReceive(Q65Geometry geometry, Q65RxConfiguration configuration,
        string deviceId, Action<long, Q65Decode[]> results, Action<string> status)
    {
        Volatile.Write(ref sdr, deviceId.Length == 0);
        receiver = new LocalQ65Receive(geometry, configuration, results, status,
            spectrum => Interlocked.Exchange(ref latestSpectrum, spectrum));
        if (deviceId.Length == 0) return;
        input = new InputSoundcard<float>(deviceId, 48000);
        input.SamplesAvailable += (_, e) => Receiver?.Push(e);
        input.Enabled = true;
        if (!input.IsRunning) throw new IOException("RX soundcard could not start.");
    }

    internal void PushSdr(DataEventArgs<float> samples)
    {
        if (Volatile.Read(ref sdr)) Receiver?.Push(samples);
    }

    internal float[]? TakeSpectrum() => Interlocked.Exchange(ref latestSpectrum, null);

    internal void StopReceive()
    {
        if (automaticExchange) CancelTransmission();
        Volatile.Write(ref sdr, false);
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

    internal void CancelTransmission() => transmission?.Cancel();

    internal void EndTransmission(CancellationTokenSource completed)
    {
        if (!ReferenceEquals(transmission, completed)) return;
        transmission = null;
        automaticExchange = false;
        completed.Dispose();
    }
}
