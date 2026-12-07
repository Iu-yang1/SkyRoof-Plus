namespace SkyRoof.Telemetry;

public sealed record KissDataFrame(int Port, byte[] Payload);

/// <summary>Incremental KISS data-command parser; one instance per connection.</summary>
public sealed class KissDataDecoder
{
    private readonly List<byte> buffer = new();
    private readonly int maxPayload;
    private bool inFrame;
    private bool escaped;
    private bool invalid;

    public KissDataDecoder(int maxPayload = 100)
    {
        if (maxPayload < 1) throw new ArgumentOutOfRangeException(nameof(maxPayload));
        this.maxPayload = maxPayload;
    }

    public IReadOnlyList<KissDataFrame> Feed(ReadOnlySpan<byte> bytes)
    {
        var frames = new List<KissDataFrame>();
        foreach (byte value in bytes)
        {
            if (value == 0xC0)
            {
                if (inFrame && !invalid && !escaped && buffer.Count > 1 && (buffer[0] & 0x0F) == 0)
                    frames.Add(new KissDataFrame(buffer[0] >> 4, buffer.Skip(1).ToArray()));
                buffer.Clear();
                inFrame = true;
                escaped = invalid = false;
                continue;
            }
            if (!inFrame || invalid) continue;
            if (escaped)
            {
                escaped = false;
                if (value == 0xDC) buffer.Add(0xC0);
                else if (value == 0xDD) buffer.Add(0xDB);
                else invalid = true;
            }
            else if (value == 0xDB) escaped = true;
            else buffer.Add(value);
            if (buffer.Count - 1 > maxPayload) invalid = true;
        }
        return frames;
    }
}

/// <summary>HDLC / NRZI / G3RUH symbol encoder, independent of audio and radio PTT.</summary>
public static class Arica2G3ruh
{
    public const int SymbolRate = 4800;

    /// <summary>Returns a stream of 0/1 symbols, including FCS, bit stuffing, and flags.
    /// The radio-specific pulse shaping and modulation stages consume these symbols.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> payload, int preambleFlags, int tailFlags)
    {
        if (payload.Length != Arica2Protocol.UplinkSize)
            throw new ArgumentException("ARICA-2 uplink payload must be 19 bytes without FCS.", nameof(payload));
        if (preambleFlags < 1) throw new ArgumentOutOfRangeException(nameof(preambleFlags));
        if (tailFlags < 1) throw new ArgumentOutOfRangeException(nameof(tailFlags));
        var symbols = new List<byte>();
        int level = 0;
        int history = 0;

        void Emit(int bit)
        {
            if (bit == 0) level ^= 1;
            // history bit 0 is the most recently transmitted scrambled symbol.
            int scrambled = level ^ ((history >> 11) & 1) ^ ((history >> 16) & 1);
            history = ((history << 1) | scrambled) & 0x1FFFF;
            symbols.Add((byte)scrambled);
        }

        void Flag()
        {
            for (int i = 0; i < 8; i++) Emit((0x7E >> i) & 1);
        }

        for (int i = 0; i < preambleFlags; i++) Flag();
        int ones = 0;
        foreach (byte value in Arica2Protocol.AppendFcs(payload))
        {
            for (int i = 0; i < 8; i++)
            {
                int bit = (value >> i) & 1;
                Emit(bit);
                if (bit == 0) ones = 0;
                else if (++ones == 5) { Emit(0); ones = 0; }
            }
        }
        for (int i = 0; i < tailFlags; i++) Flag();
        return symbols.ToArray();
    }
}
