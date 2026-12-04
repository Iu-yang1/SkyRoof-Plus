using System.Net;
using System.Net.Sockets;
using SkyRoof.Orbit.Contracts;

namespace SkyRoof;

public partial class FrequencyWidget
{
    private readonly System.Windows.Forms.Timer wsjtxEchoTimer = new() { Interval = 100 };
    private UdpClient? wsjtxEchoSocket;
    private int wsjtxEchoPort = -1;
    private readonly Dictionary<string,(long Slot, string Message, uint Audio, bool Keyed)> wsjtxTx = new();

    private void InitializeWsjtxEcho()
    {
        wsjtxEchoTimer.Tick += (_, _) => PollWsjtxEcho();
        wsjtxEchoTimer.Start();
        Disposed += (_, _) =>
        {
            wsjtxEchoTimer.Dispose();
            wsjtxEchoSocket?.Dispose();
        };
    }

    private void PollWsjtxEcho()
    {
        if (ctx == null) return;
        int port = TxEchoEnabled ? ctx.Settings.Afc.WsjtxEchoPort : 0;
        if (port != wsjtxEchoPort)
        {
            wsjtxEchoSocket?.Dispose();
            wsjtxEchoSocket = null;
            wsjtxEchoPort = port;
            wsjtxTx.Clear();
            if (port is > 0 and <= 65535)
            {
                try { wsjtxEchoSocket = new UdpClient(new IPEndPoint(IPAddress.Loopback, port)); }
                catch (SocketException ex) { Serilog.Log.Warning(ex, "TX AFC WSJT-X UDP bind failed on port {Port}", port); }
            }
        }
        if (wsjtxEchoSocket is not { } socket) return;
        try
        {
            // One reader, bounded work per UI tick. This socket never sends
            // commands to WSJT-X or starts a transmitter.
            for (int i = 0; i < 64 && socket.Available > 0; i++)
            {
                IPEndPoint remote = new(IPAddress.Loopback, 0);
                byte[] packet = socket.Receive(ref remote);
                if (WsjtxEchoEvent.Parse(packet) is { } message)
                    OnWsjtxEchoEvent(message, DateTime.UtcNow);
            }
        }
        catch (SocketException ex) { Serilog.Log.Warning(ex, "TX AFC WSJT-X UDP receive failed"); }
    }

    private void OnWsjtxEchoEvent(WsjtxEchoEvent message, DateTime utc)
    {
        if (!TxEchoAvailable || !TxEchoEnabled || CwEchoMeasuring) return;
        if (message is WsjtxEchoEvent.Status status)
        {
            long slot = utc.Ticks / 75_000_000;
            bool known = wsjtxTx.TryGetValue(status.Id, out var previous);
            if (!status.Transmitting)
            {
                if (known) wsjtxTx[status.Id] = (previous.Slot, previous.Message, previous.Audio, false);
                return;
            }
            if (!string.Equals(status.Call, ctx.Settings.User.Call, StringComparison.OrdinalIgnoreCase)) return;
            // Status may report either the RX dial or a separate TX instance's dial.
            double dial = status.DialHz;
            if (Math.Abs(dial - RadioLink.CorrectedDownlinkFrequency) > 12000 &&
                Math.Abs(dial - RadioLink.CorrectedUplinkFrequency) > 12000) return;
            if (known && previous.Keyed)
            {
                // A periodic transmitting heartbeat arriving after the slot
                // boundary is not evidence that the previous burst changed.
                if (previous.Message != status.Message || previous.Audio != status.TxAudioHz)
                    InvalidateFt4Echo("wsjtx:" + status.Id, previous.Slot);
                return;
            }
            // Ignore a late first TX status that cannot describe an FT4 burst
            // in this slot; never synthesize a reference for the next slot.
            if (utc.Ticks % 75_000_000 >= 60_000_000) return;
            wsjtxTx[status.Id] = (slot, status.Message, status.TxAudioHz, true);
            CaptureFt4Echo("wsjtx:" + status.Id, slot, status.Message, status.TxAudioHz);
        }
        else if (message is WsjtxEchoEvent.Decode decode)
        {
            long slot = WsjtxEchoEvent.ResolveFt4Slot(utc, decode.Milliseconds);
            string rx = ctx.Settings.Afc.WsjtxEchoReceiverId;
            foreach (var id in wsjtxTx.Keys)
            {
                if (decode.Id != (string.IsNullOrEmpty(rx) ? id : rx)) continue;
                if (AcceptFt4Echo("wsjtx:" + id, slot, decode.Message, decode.AudioHz)) break;
            }
        }
    }
}
