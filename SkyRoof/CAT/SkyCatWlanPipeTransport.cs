using System.IO.Pipes;
using SkyCat;

namespace SkyRoof;

// Runs inside the existing isolated SkyCAT worker process.
internal sealed class SkyCatWlanPipeTransport : ICatTransport
{
    private readonly string name;
    internal SkyCatWlanPipeTransport(string name) => this.name = name;
    private readonly object gate = new();
    private readonly Queue<byte> pending = new();
    private NamedPipeClientStream? pipe;
    private const int Capacity = 1024 * 1024;
    public string Description => "IC-705 authenticated WLAN CI-V";
    public bool? EchoExpected => false;
    public int ReadTimeout { get; set; } = 1500;
    public bool IsOpen { get { lock (gate) return pipe != null; } }
    public int BytesToRead { get { lock (gate) return pending.Count; } }

    public void Open()
    {
        Close();
        var connection = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            connection.Connect(2000);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var abort = deadline.Token.Register(connection.Dispose);
            int ready = connection.ReadByte();
            if (ready != (byte)'R') throw new IOException("WLAN CI-V grant not ready.");
            lock (gate) pipe = connection;
            _ = PumpAsync(connection);
        }
        catch { connection.Dispose(); throw; }
    }

    private async Task PumpAsync(NamedPipeClientStream connection)
    {
        try
        {
            while (true)
            {
                byte[] data = await IcomWlanCatFraming.ReadAsync(connection, CancellationToken.None).ConfigureAwait(false);
                lock (gate)
                {
                    if (pipe != connection) return;
                    if (pending.Count + data.Length > Capacity)
                        throw new IOException("WLAN CI-V transport receive buffer overflow.");
                    foreach (byte value in data) pending.Enqueue(value);
                    Monitor.PulseAll(gate);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidDataException)
        {
            Serilog.Log.Debug(ex, "WLAN CI-V pipe closed");
            Retire(connection);
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        lock (gate)
        {
            WaitForData();
            int size = Math.Min(count, pending.Count);
            for (int i = 0; i < size; i++) buffer[offset + i] = pending.Dequeue();
            return size;
        }
    }

    private void WaitForData()
    {
        var deadline = Environment.TickCount64 + ReadTimeout;
        while (pending.Count == 0)
        {
            if (pipe == null) throw new IOException("WLAN CI-V grant closed.");
            long left = deadline - Environment.TickCount64;
            if (left <= 0 || !Monitor.Wait(gate, (int)Math.Min(left, int.MaxValue)))
                throw new TimeoutException("WLAN CI-V reply timed out.");
        }
    }

    public int ReadByte()
    {
        lock (gate)
        {
            WaitForData();
            return pending.Dequeue();
        }
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        NamedPipeClientStream connection;
        lock (gate) connection = pipe ?? throw new IOException("WLAN CI-V grant closed.");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var abort = deadline.Token.Register(connection.Dispose);
            byte[] packet = new byte[count + 4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(packet, count);
            buffer.AsSpan(offset, count).CopyTo(packet.AsSpan(4));
            connection.Write(packet);
        }
        catch { Retire(connection); throw; }
    }

    public void ReplyTimedOut() => Close();
    public void Close()
    {
        NamedPipeClientStream? connection;
        lock (gate) connection = pipe;
        if (connection != null) Retire(connection);
    }

    private void Retire(NamedPipeClientStream connection)
    {
        lock (gate)
        {
            if (pipe != connection) return;
            pipe = null;
            pending.Clear();
            Monitor.PulseAll(gate);
        }
        connection.Dispose();
    }
}
