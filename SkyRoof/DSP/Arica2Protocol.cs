using System.Text;

namespace SkyRoof.Telemetry;

public enum Arica2MessageType { Download, Upload, Confirm, Parrot }

/// <summary>ARICA-2 amateur application frames. KISS payloads exclude the HDLC FCS.</summary>
public static class Arica2Protocol
{
    public const int PacketCount = 325;
    public const int GroupSize = 25;
    public const int DataSize = 97;
    public const int DownlinkSize = 100;
    public const int UplinkSize = 19;

    public static byte[] ImageRequest(string callsign, int group)
    {
        if (group is < 0 or >= PacketCount / GroupSize)
            throw new ArgumentOutOfRangeException(nameof(group));
        var frame = BaseFrame(callsign);
        frame[3] = 0x80;
        frame[4] = (byte)(0x80 | group); // Official generator defaults unused message ID to 1.
        return frame;
    }

    public static byte[] MessageRequest(string callsign, Arica2MessageType type, int slot = 0, string message = "")
    {
        if ((int)type is < 0 or > 3)
            throw new ArgumentOutOfRangeException(nameof(type));
        if (type == Arica2MessageType.Download && slot is < 1 or > 20)
            throw new ArgumentOutOfRangeException(nameof(slot));
        if (type is not (Arica2MessageType.Upload or Arica2MessageType.Parrot) && message.Length != 0)
            throw new ArgumentException("This command has no message body.", nameof(message));
        if (message.Length > 8 || message.Any(c => c is < ' ' or > '~'))
            throw new ArgumentException("Message must contain at most eight printable ASCII bytes.", nameof(message));
        if (type != Arica2MessageType.Download) slot = 0;
        var frame = BaseFrame(callsign);
        frame[3] = (byte)(0x40 | ((int)type << 4) | (slot >> 1));
        frame[4] = (byte)((slot & 1) << 7);
        Encoding.ASCII.GetBytes(message).CopyTo(frame, 11);
        return frame;
    }

    private static byte[] BaseFrame(string callsign)
    {
        callsign = callsign.Trim().ToUpperInvariant();
        if (callsign.Length is < 1 or > 6 || callsign.Any(c => !(c is >= 'A' and <= 'Z' || c is >= '0' and <= '9')))
            throw new ArgumentException("Use a 1–6 character amateur callsign without SSID.", nameof(callsign));
        var frame = new byte[UplinkSize];
        frame[0] = 0x42;
        frame[1] = 0xF8;
        frame[2] = 0xBD;
        Encoding.ASCII.GetBytes(callsign.PadRight(6)).CopyTo(frame, 5);
        return frame;
    }

    // Accept only the documented amateur application operations, never raw RF frames.
    public static bool TryDecodeUplink(ReadOnlySpan<byte> frame, out string callsign,
        out string operation, out int group, out int slot, out string message)
    {
        callsign = operation = message = ""; group = slot = 0;
        if (frame.Length != UplinkSize || frame[0] != 0x42 || frame[1] != 0xF8 || frame[2] != 0xBD)
            return false;
        callsign = Encoding.ASCII.GetString(frame.Slice(5, 6)).TrimEnd(' ');
        if (callsign.Length == 0 || callsign.Any(c => !(c is >= 'A' and <= 'Z' || c is >= '0' and <= '9'))) return false;
        if ((frame[3] & 0xC0) == 0x80)
        {
            group = frame[4] & 0x7F;
            if (group >= 13) return false;
            operation = "image";
            return true;
        }
        if ((frame[3] & 0xC0) != 0x40) return false;
        int type = (frame[3] >> 4) & 3;
        slot = ((frame[3] & 15) << 1) | (frame[4] >> 7);
        operation = type switch { 0 => "download", 1 => "upload", 2 => "confirm", _ => "parrot" };
        if (type == 0 && slot is < 1 or > 20) return false;
        if (type is 1 or 3)
        {
            var body = frame[11..];
            int zero = body.IndexOf((byte)0);
            if (zero >= 0) body = body[..zero];
            foreach (byte value in body) if (value is < 32 or > 126) return false;
            message = Encoding.ASCII.GetString(body);
        }
        return true;
    }

    public static ushort Fcs(ReadOnlySpan<byte> payload)
    {
        ushort crc = 0xFFFF;
        foreach (byte value in payload)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (ushort)((crc >> 1) ^ ((crc & 1) != 0 ? 0x8408 : 0));
        }
        return (ushort)~crc;
    }

    public static byte[] AppendFcs(ReadOnlySpan<byte> payload)
    {
        var frame = new byte[payload.Length + 2];
        payload.CopyTo(frame);
        ushort crc = Fcs(payload);
        frame[^2] = (byte)crc;
        frame[^1] = (byte)(crc >> 8);
        return frame;
    }

    public static byte[] EncodeKiss(ReadOnlySpan<byte> payload, int port = 0)
    {
        if (port is < 0 or > 15) throw new ArgumentOutOfRangeException(nameof(port));
        var frame = new List<byte>(payload.Length + 3) { 0xC0, (byte)(port << 4) };
        foreach (byte value in payload)
        {
            if (value == 0xC0) { frame.Add(0xDB); frame.Add(0xDC); }
            else if (value == 0xDB) { frame.Add(0xDB); frame.Add(0xDD); }
            else frame.Add(value);
        }
        frame.Add(0xC0);
        return frame.ToArray();
    }

    public static bool TryReadImagePacket(ReadOnlySpan<byte> frame, out int commandId, out int packetId)
    {
        commandId = packetId = 0;
        if (frame.Length != DownlinkSize || (frame[0] & 0x80) != 0) return false;
        packetId = (frame[1] << 3) | (frame[2] >> 5);
        if (packetId is < 1 or > PacketCount) return false;
        commandId = frame[0] & 0x7F;
        return true;
    }
}

/// <summary>RF packet availability, not JPEG image completeness.</summary>
public sealed record Arica2GroupProgress(int Index, int FirstPacketId, int LastPacketId,
    int Received, IReadOnlyList<int> MissingPacketIds)
{
    public int Missing => MissingPacketIds.Count;
}

public sealed record Arica2ImageProgress(int CommandId, int Received, int Conflicts,
    IReadOnlyList<Arica2GroupProgress> Groups, int? SuggestedGroupIndex);

public enum Arica2PacketResult { Added, Duplicate, Conflict, NotImage, OtherCommand }

/// <summary>A single command-ID candidate. A caller must explicitly choose whether different
/// command IDs represent the same capture; they are not automatically merged.</summary>
public sealed class Arica2ImagePackets
{
    private readonly byte[]?[] packets = new byte[]?[Arica2Protocol.PacketCount];
    public int CommandId { get; }
    public int Count { get; private set; }
    public int Conflicts { get; private set; }

    public Arica2ImagePackets(int commandId)
    {
        if (commandId is < 0 or > 127) throw new ArgumentOutOfRangeException(nameof(commandId));
        CommandId = commandId;
    }

    public Arica2PacketResult Add(ReadOnlySpan<byte> frame)
    {
        if (!Arica2Protocol.TryReadImagePacket(frame, out int command, out int id))
            return Arica2PacketResult.NotImage;
        if (command != CommandId) return Arica2PacketResult.OtherCommand;
        var data = frame[3..];
        var existing = packets[id - 1];
        if (existing != null)
        {
            if (data.SequenceEqual(existing)) return Arica2PacketResult.Duplicate;
            Conflicts++;
            return Arica2PacketResult.Conflict;
        }
        packets[id - 1] = data.ToArray();
        Count++;
        return Arica2PacketResult.Added;
    }

    internal byte[]? PayloadAt(int id) => packets[id - 1];

    internal Arica2ImagePackets CopyAs(int command)
    {
        var copy = new Arica2ImagePackets(command);
        copy.MergeFrom(this);
        return copy;
    }

    internal void MergeFrom(Arica2ImagePackets source)
    {
        for (int id = 1; id <= Arica2Protocol.PacketCount; id++)
            if (PayloadAt(id) == null && source.PayloadAt(id) is byte[] payload)
            {
                packets[id - 1] = payload.ToArray();
                Count++;
            }
    }

    // A common JPEG header or zero padding is not evidence of image identity.
    // Require two distinct high-diversity matching packets, and no disagreement
    // anywhere in the overlapping RF positions. Do not use transitive identity.
    internal bool CanAssociate(Arica2ImagePackets other)
    {
        if (Conflicts != 0 || other.Conflicts != 0) return false;
        var matches = new HashSet<string>();
        foreach (var (a, b) in packets.Zip(other.packets))
        {
            if (a == null || b == null) continue;
            if (!a.AsSpan().SequenceEqual(b)) return false;
            if (a.Distinct().Count() >= 32) matches.Add(Convert.ToHexString(a));
        }
        return matches.Count >= 2;
    }

    // Estimate marginal repair opportunity: missing packets adjacent to known
    // data can reconnect a broken scan interval. Prefer those over empty padding
    // regions when there is already a JPEG candidate; report as a heuristic.
    internal int? RepairGroup()
    {
        if (Count == Arica2Protocol.PacketCount) return null;
        var progress = GetProgress();
        return progress.Groups.Where(g => g.Missing > 0)
            .Select(g => new { g.Index, g.Missing, Boundary = g.MissingPacketIds.Count(id =>
                PayloadAt(id == 1 ? 325 : id - 1) != null ||
                PayloadAt(id == 325 ? 1 : id + 1) != null) })
            .OrderByDescending(g => g.Boundary).ThenByDescending(g => g.Missing)
            .ThenBy(g => g.Index).First().Index;
    }

    public int ReceivedInGroup(int group)
    {
        if (group is < 0 or >= 13) throw new ArgumentOutOfRangeException(nameof(group));
        return packets.Skip(group * 25).Take(25).Count(p => p != null);
    }

    /// <summary>Snapshot for display and operator-selected requests. A recommendation
    /// is based only on missing RF packets; it does not queue or transmit anything.
    /// Call on the image store's owning thread, like Add and extraction.</summary>
    public Arica2ImageProgress GetProgress()
    {
        var groups = new List<Arica2GroupProgress>();
        for (int group = 0; group < Arica2Protocol.PacketCount / Arica2Protocol.GroupSize; group++)
        {
            int first = group * Arica2Protocol.GroupSize + 1;
            int last = first + Arica2Protocol.GroupSize - 1;
            var missing = new List<int>();
            for (int id = first; id <= last; id++)
                if (packets[id - 1] == null) missing.Add(id);
            groups.Add(new Arica2GroupProgress(group, first, last,
                Arica2Protocol.GroupSize - missing.Count, missing.AsReadOnly()));
        }
        int? suggested = groups.Where(g => g.Missing > 0)
            .OrderByDescending(g => g.Missing).ThenBy(g => g.Index)
            .Select(g => (int?)g.Index).FirstOrDefault();
        return new Arica2ImageProgress(CommandId, Count, Conflicts, groups.AsReadOnly(), suggested);
    }

    public Arica2PartialImage? RecoverPartial()
    {
        var ring = new int[Arica2Protocol.PacketCount * Arica2Protocol.DataSize];
        Array.Fill(ring, -1);
        int offset = 0;
        foreach (var packet in packets)
        {
            if (packet != null)
                foreach (byte value in packet) ring[offset++] = value;
            else offset += Arica2Protocol.DataSize;
        }
        return Arica2PartialJpeg.Recover(ring);
    }

    /// <summary>Lossless candidate extraction only. Never compress gaps or synthesize JPEG bytes.
    /// The result is structurally bounded by SOI/EOI and still needs an independent JPEG decoder.</summary>
    public byte[]? ExtractContiguousJpeg()
    {
        int capacity = Arica2Protocol.PacketCount * Arica2Protocol.DataSize;
        int block = Arica2Protocol.DataSize;

        int Read(int position)
        {
            position = (position % capacity + capacity) % capacity;
            var packet = packets[position / block];
            return packet == null ? -1 : packet[position % block];
        }

        for (int start = 0; start < capacity; start++)
        {
            // The supplied v4 template begins with a zero restart count, then FF D8 FF DB.
            // Every 97 logical bytes another restart count is inserted, independently of RF packet boundaries.
            if (Read(start - 1) != 0 || Read(start) != 0xFF || Read(start + 1) != 0xD8 ||
                Read(start + 2) != 0xFF || Read(start + 3) != 0xDB) continue;
            var jpeg = new List<byte>();
            for (int offset = 0; offset < capacity - 1; offset++)
            {
                int value = Read(start + offset);
                if (value < 0) break;
                if ((offset + 1) % block == 0) continue; // Restart-count byte, not JPEG entropy.
                jpeg.Add((byte)value);
                if (jpeg.Count >= 2 && jpeg[^2] == 0xFF && jpeg[^1] == 0xD9)
                    return jpeg.ToArray();
            }
        }
        return null;
    }
}
