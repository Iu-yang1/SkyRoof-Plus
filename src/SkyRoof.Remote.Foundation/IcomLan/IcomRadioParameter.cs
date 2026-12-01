using System.Globalization;

namespace SkyRoof.Remote.Foundation.IcomLan;

// One allowlisted radio register per transaction. These fields use the
// IC-9700 27 xx scope protocol already exercised by the desktop/SkyCAT.
public sealed record IcomRadioParameter(string Key, byte[] Query, int Length,
    string SkyCatRead, string SkyCatWritePrefix, string[]? Choices = null)
{
    public static IcomRadioParameter Resolve(string name, bool sub, int range, int edge)
    {
        byte rx = sub ? (byte)1 : (byte)0;
        string receiver = sub ? "SUB" : "MAIN";
        IcomRadioParameter Scope(string key, byte op, int size, string[]? choices = null) =>
            new(key, [0x27, op, rx], size, $"U SCOPE_READ_FIELD {receiver}.{key}",
                $"U SCOPE_{key} {receiver}", choices);
        IcomRadioParameter Global(string key, byte op, string write, string[] choices) =>
            new(key, [0x27, op], 1, $"U SCOPE_READ_FIELD {key}", "U " + write, choices);
        return name switch
        {
            "SELECT" => Global(name, 0x12, "SCOPE_SELECT", ["MAIN", "SUB"]),
            "MODE" => Scope(name, 0x14, 1, ["CENTER", "FIXED", "SCROLL-C", "SCROLL-F"]),
            "SPAN" => Scope(name, 0x15, 5),
            "EDGE" => Scope(name, 0x16, 1),
            "REF" => Scope(name, 0x19, 3),
            "SPEED" => Scope(name, 0x1A, 1, ["FAST", "MID", "SLOW"]),
            "TX" => Global(name, 0x1B, "SCOPE_TX", ["0", "1"]),
            "CENTER" => Global(name, 0x1C, "SCOPE_CENTER_TYPE", ["FILTER", "CARRIER", "ABS"]),
            "VBW" => Scope(name, 0x1D, 1, ["NARROW", "WIDE"]),
            "MARKER" => Global(name, 0x20, "SCOPE_MARKER", ["FILTER", "CARRIER"]),
            "FIXED_EDGE" when range is >= 1 and <= 3 && edge is >= 1 and <= 4 =>
                new(name, [0x27, 0x1E, (byte)range, (byte)edge], 10,
                    $"U SCOPE_READ_EDGE {range} {edge}", $"U SCOPE_FIXED_EDGE {range} {edge}"),
            "RF_GAIN" => new(name, [0x14, 0x02], 2, "U RF_GAIN_READ", "U RF_GAIN"),
            _ => throw new ArgumentException("Unknown radio parameter or invalid fixed-edge selector.")
        };
    }

    public byte[] Encode(string value)
    {
        if (Choices is { } choices)
        {
            int index = Array.IndexOf(choices, value);
            if (index < 0) throw new ArgumentException("Invalid radio parameter choice.");
            return [(byte)index];
        }
        return Key switch
        {
            "SPAN" => Frequency(ParseSpan(value)),
            "EDGE" => [(byte)ParseInteger(value, 1, 4)],
            "RF_GAIN" => EncodeGain(ParseInteger(value, 0, 255)),
            "REF" => EncodeReference(value),
            "FIXED_EDGE" => EncodeEdges(value),
            _ => throw new ArgumentException("Unknown radio parameter.")
        };
    }

    public string Decode(byte[] data)
    {
        if (data.Length != Length) throw new InvalidDataException("Radio parameter length mismatch.");
        if (Choices is { } choices)
            return data[0] < choices.Length ? choices[data[0]] : throw new InvalidDataException("Invalid radio parameter readback.");
        string value = Key switch
        {
            "SPAN" => DecodeFrequency(data).ToString(CultureInfo.InvariantCulture),
            "EDGE" => data[0].ToString(CultureInfo.InvariantCulture),
            "RF_GAIN" => DecodeGain(data).ToString(CultureInfo.InvariantCulture),
            "REF" => DecodeReference(data).ToString("0.0", CultureInfo.InvariantCulture),
            "FIXED_EDGE" => $"{DecodeFrequency(data[..5])} {DecodeFrequency(data[5..])}",
            _ => throw new InvalidDataException("Unknown radio parameter.")
        };
        Encode(value);
        return value;
    }

    public string ParseSkyCatReadback(string reply)
    {
        if (Key == "FIXED_EDGE")
        {
            string prefix = $"RANGE={Query[2]};EDGE={Query[3]};LOWER=";
            if (!reply.StartsWith(prefix, StringComparison.Ordinal))
                throw new IOException("Fixed-edge readback selector mismatch.");
            string[] edges = reply[prefix.Length..].Split(";UPPER=", StringSplitOptions.None);
            if (edges.Length != 2) throw new IOException("Invalid fixed-edge readback.");
            return Decode(Encode(string.Join(" ", edges)));
        }
        if (Key == "RF_GAIN") return Decode(Encode(reply));
        string field = SkyCatRead.Split(' ')[^1] + "=";
        if (!reply.StartsWith(field, StringComparison.Ordinal))
            throw new IOException("Scope readback field mismatch.");
        return Decode(Encode(reply[field.Length..]));
    }

    private static int ParseInteger(string value, int min, int max) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
        number >= min && number <= max ? number : throw new ArgumentException("Invalid integer radio parameter.");

    private static long ParseSpan(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long hz) &&
        hz is 2500 or 5000 or 10000 or 25000 or 50000 or 100000 or 250000 or 500000
            ? hz : throw new ArgumentException("Unsupported scope span.");

    private static byte[] Frequency(long hz) =>
        global::SkyRoof.IcomCivFrequencyCodec.TryEncode(hz, 5, out var bytes) ? bytes :
            throw new ArgumentException("Invalid BCD frequency.");

    private static long DecodeFrequency(byte[] bytes) =>
        global::SkyRoof.IcomCivFrequencyCodec.TryDecode(bytes, out long hz) ? hz :
            throw new InvalidDataException("Invalid frequency readback.");

    private static byte[] EncodeGain(int gain) =>
        [(byte)(gain / 100), (byte)((gain / 10 % 10 << 4) | gain % 10)];

    private static int DecodeGain(byte[] data)
    {
        if (data[0] > 2 || (data[1] >> 4) > 9 || (data[1] & 15) > 9)
            throw new InvalidDataException("Invalid gain BCD.");
        return data[0] * 100 + (data[1] >> 4) * 10 + (data[1] & 15);
    }

    private static byte[] EncodeReference(string value)
    {
        if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out decimal db) || db < -20 || db > 20 || db * 2 != decimal.Truncate(db * 2))
            throw new ArgumentException("Reference must be -20 to 20 dB in 0.5 dB steps.");
        int tenths = (int)(Math.Abs(db) * 10);
        int whole = tenths / 10;
        return [(byte)((whole / 10 << 4) | whole % 10), (byte)(tenths % 10 << 4), (byte)(db < 0 ? 1 : 0)];
    }

    private static decimal DecodeReference(byte[] data)
    {
        if ((data[0] >> 4) > 2 || (data[0] & 15) > 9 || data[1] is not (0 or 0x50) || data[2] > 1)
            throw new InvalidDataException("Invalid reference BCD.");
        return ((data[0] >> 4) * 10 + (data[0] & 15) + (data[1] >> 4) / 10m) * (data[2] == 1 ? -1 : 1);
    }

    private byte[] EncodeEdges(string value)
    {
        string[] parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        (long minimum, long maximum) = Query[2] switch
        {
            1 => (144_000_000, 148_000_000),
            2 => (430_000_000, 450_000_000),
            3 => (1_240_000_000, 1_300_000_000),
            _ => throw new ArgumentException("Invalid fixed-edge range.")
        };
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long low) ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long high) ||
            low < minimum || high > maximum || high <= low || low % 1000 != 0 || high % 1000 != 0)
            throw new ArgumentException("Fixed edges must be ordered, within the selected band and at 1 kHz resolution.");
        return [.. Frequency(low), .. Frequency(high)];
    }
}
