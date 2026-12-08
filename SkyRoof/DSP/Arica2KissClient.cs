using System.Net.Sockets;

namespace SkyRoof.Telemetry;

/// <summary>External modem owns RF, FCS, and PTT. A successful write means queued
/// at the transport, not confirmed RF transmission. No automatic reconnect/resend.</summary>
public sealed class Arica2KissClient : IAsyncDisposable
{
    private readonly TcpClient socket = new() { NoDelay = true };
    private readonly SemaphoreSlim writes = new(1, 1);
    private readonly KissDataDecoder decoder = new(100);
    private NetworkStream? stream;

    public async Task ConnectAsync(string host, int port, CancellationToken ct)
    {
        await socket.ConnectAsync(host, port, ct);
        stream = socket.GetStream();
    }

    public async Task QueueAsync(byte[] payload, int port, CancellationToken ct)
    {
        if (payload.Length != Arica2Protocol.UplinkSize)
            throw new ArgumentException("Expected 19 application bytes without FCS.", nameof(payload));
        var output = stream ?? throw new InvalidOperationException("KISS modem not connected.");
        await writes.WaitAsync(ct);
        try { await output.WriteAsync(Arica2Protocol.EncodeKiss(payload, port), ct); }
        finally { writes.Release(); }
    }

    public async IAsyncEnumerable<KissDataFrame> ReadAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var input = stream ?? throw new InvalidOperationException("KISS modem not connected.");
        var buffer = new byte[1024];
        while (true)
        {
            int count = await input.ReadAsync(buffer, ct);
            if (count == 0) yield break;
            foreach (var frame in decoder.Feed(buffer.AsSpan(0, count)))
                yield return frame;
        }
    }

    public ValueTask DisposeAsync()
    {
        socket.Dispose();
        // Do not dispose the semaphore while a pending writer is unwinding.
        return ValueTask.CompletedTask;
    }
}
