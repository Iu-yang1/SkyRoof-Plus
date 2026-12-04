using System.Buffers.Binary;
using System.Text;

namespace SkyRoof.Orbit.Contracts;

// WSJT-X NetworkMessage.hpp: QDataStream big-endian schema 2/3.
// Decode has no own-echo bit: association with an actual TX Status is
// performed by the caller, not inferred from the callsign alone.
public abstract record WsjtxEchoEvent(string Id)
{
    public sealed record Status(string Instance, ulong DialHz, string Mode, string Call,
        bool Transmitting, uint TxAudioHz, string Message) : WsjtxEchoEvent(Instance);
    public sealed record Decode(string Instance, uint Milliseconds, uint AudioHz,
        string Mode, string Message) : WsjtxEchoEvent(Instance);

    public static WsjtxEchoEvent? Parse(ReadOnlySpan<byte> packet)
    {
        try
        {
            var reader = new Reader(packet);
            if (reader.U32() != 0xadbccbda || reader.U32() is not (2 or 3)) return null;
            uint type = reader.U32();
            if (type is not (1 or 2)) return null;
            string id = reader.String();
            return type == 1 ? ReadStatus(ref reader, id) : ReadDecode(ref reader, id);
        }
        catch (InvalidDataException) { return null; }
    }

    private static Status? ReadStatus(ref Reader r, string id)
    {
        ulong dial = r.U64();
        string mode = r.String();
        r.String(); r.String();
        string txMode = r.String();
        r.Bool();
        bool transmitting = r.Bool();
        r.Bool(); r.U32();
        uint tx = r.U32();
        string call = r.String();
        r.String(); r.String(); r.Bool(); r.String(); r.Bool(); r.Byte();
        r.U32(); r.U32(); r.String();
        string message = r.String();
        return mode == "FT4" && txMode == "FT4" && !string.IsNullOrWhiteSpace(id)
            ? new(id, dial, mode, call, transmitting, tx, message) : null;
    }

    private static Decode? ReadDecode(ref Reader r, string id)
    {
        bool fresh = r.Bool();
        uint ms = r.U32();
        r.U32(); r.U64();
        uint audio = r.U32();
        string mode = r.String(), message = r.String();
        bool low = r.Bool(), offAir = r.Bool();
        return fresh && !low && !offAir && ms < 86_400_000 && mode == "+"
            ? new(id, ms, audio, mode, message) : null;
    }

    public static long ResolveFt4Slot(DateTime nowUtc, uint milliseconds)
    {
        DateTime utc = nowUtc.Date.AddMilliseconds(milliseconds);
        if (utc - nowUtc > TimeSpan.FromHours(12)) utc = utc.AddDays(-1);
        else if (nowUtc - utc > TimeSpan.FromHours(12)) utc = utc.AddDays(1);
        return utc.Ticks / 75_000_000;
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> remaining = bytes;
        private ReadOnlySpan<byte> Take(int n)
        {
            if (n < 0 || remaining.Length < n) throw new InvalidDataException("Truncated WSJT-X packet");
            var result = remaining[..n];
            remaining = remaining[n..];
            return result;
        }
        public byte Byte() => Take(1)[0];
        public bool Bool() => Byte() != 0;
        public uint U32() => BinaryPrimitives.ReadUInt32BigEndian(Take(4));
        public ulong U64() => BinaryPrimitives.ReadUInt64BigEndian(Take(8));
        public string String()
        {
            uint n = U32();
            if (n == uint.MaxValue) return "";
            if (n > int.MaxValue) throw new InvalidDataException("Invalid WSJT-X string length");
            return Encoding.UTF8.GetString(Take((int)n));
        }
    }
}
