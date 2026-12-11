using System.Buffers.Binary;
using System.IO.Pipes;
using System.Threading.Channels;

namespace SkyRoof;

// One authenticated grant, one CI-V writer. A failed local pipe retires the
// grant, so a late FB/FA cannot be delivered to a replacement CAT transaction.
internal sealed class IcomWlanCatBridge : IDisposable
{
    private readonly NamedPipeServerStream pipe;
    private readonly Channel<byte[]> outbound = Channel.CreateBounded<byte[]>(256);
    private volatile bool connected;

    internal IcomWlanCatBridge(string name)
    {
        pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    internal void Offer(byte[] payload)
    {
        if (connected && !outbound.Writer.TryWrite(payload.ToArray()))
            outbound.Writer.TryComplete(new IOException("WLAN CAT pipe receive queue overflow."));
    }

    internal async Task RunAsync(Func<byte[], CancellationToken, Task> send, CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
        using var life = CancellationTokenSource.CreateLinkedTokenSource(token);
        await pipe.WriteAsync(new byte[] { (byte)'R' }, life.Token).ConfigureAwait(false);
        connected = true;
        Task read = ReadCommandsAsync(send, life.Token);
        Task write = WriteRepliesAsync(life.Token);
        try { await await Task.WhenAny(read, write).ConfigureAwait(false); }
        finally
        {
            connected = false;
            life.Cancel();
            try { await Task.WhenAll(read, write).ConfigureAwait(false); }
            catch (OperationCanceledException) when (life.IsCancellationRequested) { }
        }
    }

    private async Task ReadCommandsAsync(Func<byte[], CancellationToken, Task> send, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            byte[] frame = await IcomWlanCatFraming.ReadAsync(pipe, token).ConfigureAwait(false);
            if (frame.Length < 6 || frame[0] != 0xFE || frame[1] != 0xFE ||
                frame[2] != 0xA4 || frame[3] != 0xE0 || frame[^1] != 0xFD)
                throw new InvalidDataException("Invalid IC-705 CI-V command frame.");
            await send(frame, token).ConfigureAwait(false);
        }
    }

    private async Task WriteRepliesAsync(CancellationToken token)
    {
        await foreach (byte[] frame in outbound.Reader.ReadAllAsync(token).ConfigureAwait(false))
            await IcomWlanCatFraming.WriteAsync(pipe, frame, token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        connected = false;
        outbound.Writer.TryComplete();
        pipe.Dispose();
    }
}

internal static class IcomWlanCatFraming
{
    internal static async Task<byte[]> ReadAsync(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is < 1 or > 65535) throw new InvalidDataException("Invalid CI-V payload length.");
        byte[] data = new byte[size];
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return data;
    }

    internal static async Task WriteAsync(Stream stream, byte[] data, CancellationToken token)
    {
        if (data.Length is < 1 or > 65535) throw new InvalidDataException("Invalid CI-V payload length.");
        byte[] packet = new byte[data.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(packet, data.Length);
        data.CopyTo(packet, 4);
        await stream.WriteAsync(packet, token).ConfigureAwait(false);
    }
}
