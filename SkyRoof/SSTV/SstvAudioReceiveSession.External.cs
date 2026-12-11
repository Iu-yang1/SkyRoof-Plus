using System.Threading.Channels;
using VE3NEA;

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

    internal void TryFeedExternalAf(DataEventArgs<float> args, bool discontinuity)
    {
        lock (gate)
        {
            if (!externalAf || channel is null || args.Count <= 0) return;
            int count = Math.Min(args.Count, args.Data.Length);
            var copy = new float[count];
            Array.Copy(args.Data, copy, count);
            if (!channel.Writer.TryWrite(new AudioBlock(copy, args.Utc, discontinuity)))
                Interlocked.Increment(ref dropped);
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
