using System.Net.Sockets;
using System.Text;
using SkyRoof.NativeRotator;

namespace SkyRoof.Remote.Device;

// One motor TCP connection, one reader. STOP writes on that connection
// without waiting for an outstanding C2 response.
internal sealed class Rc3040sMotorLink(string host, int port) : IAsyncDisposable
{
    private readonly SemaphoreSlim sendGate = new(1, 1);
    private TcpClient? client;
    private StreamReader? reader;

    private async Task EnsureConnectedAsync(CancellationToken token)
    {
        if (client is not null) return;
        var next = new TcpClient { NoDelay = true };
        try
        {
            await next.ConnectAsync(host, port, token);
            reader = new StreamReader(next.GetStream(), Encoding.ASCII, false, 1024, leaveOpen: true);
            client = next;
        }
        catch { next.Dispose(); throw; }
    }

    private async Task<StreamReader> SendAsync(byte[] bytes, CancellationToken token, Func<bool>? current = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        await sendGate.WaitAsync(timeout.Token);
        try
        {
            if (current is not null && !current())
                throw new OperationCanceledException("Native Point superseded.");
            await EnsureConnectedAsync(timeout.Token);
            var socket = client ?? throw new IOException("Motor TCP disconnected.");
            // Recheck after connecting: STOP may have superseded this request.
            if (current is not null && !current())
                throw new OperationCanceledException("Native Point superseded.");
            await socket.GetStream().WriteAsync(bytes, timeout.Token);
            return reader ?? throw new IOException("Motor TCP reader missing.");
        }
        catch { Reset(); throw; }
        finally { sendGate.Release(); }
    }

    internal async Task PointAsync(double az, double el, Func<bool> current, CancellationToken token) =>
        _ = await SendAsync(NativeRotatorCodec.Point(RotatorProtocolKind.Rc3040sLan, new(az, el)), token, current);

    internal async Task StopAsync(CancellationToken token) =>
        _ = await SendAsync(Encoding.ASCII.GetBytes("S\r"), token);

    internal async Task<RotatorPosition> ReadAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var input = await SendAsync(Encoding.ASCII.GetBytes("C2\r"), timeout.Token);
        try
        {
            for (int i = 0; i < 16; i++)
            {
                string line = await input.ReadLineAsync(timeout.Token) ?? throw new IOException("Motor TCP EOF.");
                if (NativeRotatorCodec.TryParse(RotatorProtocolKind.Rc3040sLan, Encoding.ASCII.GetBytes(line), out var position))
                    return position;
            }
            throw new IOException("No valid RC-3040S C2 readback.");
        }
        catch
        {
            await sendGate.WaitAsync(CancellationToken.None);
            try { if (ReferenceEquals(reader, input)) Reset(); }
            finally { sendGate.Release(); }
            throw;
        }
    }

    private void Reset()
    {
        client?.Dispose();
        reader?.Dispose();
        client = null;
        reader = null;
    }

    public async ValueTask DisposeAsync()
    {
        await sendGate.WaitAsync();
        try { Reset(); }
        finally { sendGate.Release(); sendGate.Dispose(); }
    }
}
