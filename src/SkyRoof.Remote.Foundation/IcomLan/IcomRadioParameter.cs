using System.Globalization;

namespace SkyRoof.Remote.Foundation.IcomLan;

// One allowlisted radio register per transaction. These fields use the
// IC-9700 27 xx scope protocol already exercised by the desktop/SkyCAT.
public sealed partial record IcomRadioParameter(string Key, byte[] Query, int Length,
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
            "CW_PITCH" => new(name, [0x14, 0x09], 2, "U FILTER_READ 1409", ""),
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
        if (Key == "CW_PITCH")
        {
            int raw=DecodeGain(data);
            if(raw>255)throw new InvalidDataException("Invalid CW pitch level.");
            return (300+5*(int)Math.Round(120.0*raw/255,MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
        }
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
        if (Key == "CW_PITCH")
        {
            byte[] frame;
            try { frame=Convert.FromHexString(reply); }
            catch(FormatException e){throw new IOException("SkyCAT CW pitch readback unavailable.",e);}
            if(frame.Length!=9||frame[0]!=0xFE||frame[1]!=0xFE||frame[2]!=0xE0||
               frame[4]!=0x14||frame[5]!=0x09||frame[8]!=0xFD)
                throw new IOException("Invalid CI-V CW pitch reply.");
            return Decode(frame[6..8]);
        }
        if (Key == "RF_GAIN") return Decode(Encode(reply));
        string field = SkyCatRead.Split(' ')[^1] + "=";
        if (!reply.StartsWith(field, StringComparison.Ordinal))
            throw new IOException("Scope readback field mismatch.");
        return Decode(Encode(reply[field.Length..]));
    }

}
