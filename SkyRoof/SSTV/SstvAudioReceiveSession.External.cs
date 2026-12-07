using System.Threading.Channels;

namespace SkyRoof.SSTV;

public sealed partial class SstvAudioReceiveSession
{
    private volatile bool externalAf;

    internal void StartExternalAf()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Stop();
        Interlocked.Exchange(ref manuallyRequestedMode, null);
        var queue = Channel.CreateBounded<AudioBlock>(new BoundedChannelOptions(16)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        var source = new CancellationTokenSource();
        lock (gate)
        {
            int version = ++epoch;
            externalAf = true;
            channel = queue;
            cancel = source;
            Interlocked.Exchange(ref dropped, 0);
            Interlocked.Exchange(ref autoVisCorrectionHz, 0);
            worker = Task.Run(() => RunAsync(queue.Reader, source.Token,
                SstvReceiveSource.CaptureAf, version, SstvIfModulation.Ssb));
            _ = worker.ContinueWith(task => queue.Writer.TryComplete(task.Exception), TaskScheduler.Default);
        }
    }

    internal async ValueTask FeedExternalAfAsync(float[] samples, CancellationToken token, DateTime sampleEndUtc = default)
    {
        ChannelWriter<AudioBlock>? writer;
        lock (gate) writer = externalAf ? channel?.Writer : null;
        if (writer is null) throw new InvalidOperationException("External SSTV RX is not running.");
        await writer.WriteAsync(new AudioBlock(samples, sampleEndUtc), token).ConfigureAwait(false);
    }
}
