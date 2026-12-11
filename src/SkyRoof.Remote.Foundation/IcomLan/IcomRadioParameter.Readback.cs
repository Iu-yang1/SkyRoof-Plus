using System.Globalization;

namespace SkyRoof.Remote.Foundation.IcomLan;

public sealed partial record IcomRadioParameter
{
    private static string DecodeCwPitch(byte[] data)
    {
        int raw = DecodeGain(data);
        if (raw > 255) throw new InvalidDataException("Invalid CW pitch level.");
        int hz = 300 + 5 * (int)Math.Round(120.0 * raw / 255, MidpointRounding.AwayFromZero);
        return hz.ToString(CultureInfo.InvariantCulture);
    }

    private string ParseCwPitchReadback(string reply)
    {
        byte[] frame;
        try { frame = Convert.FromHexString(reply); }
        catch (FormatException e) { throw new IOException("SkyCAT CW pitch readback unavailable.", e); }
        if (frame.Length != 9 || frame[0] != 0xFE || frame[1] != 0xFE || frame[2] != 0xE0 ||
            frame[4] != 0x14 || frame[5] != 0x09 || frame[8] != 0xFD)
            throw new IOException("Invalid CI-V CW pitch reply.");
        return Decode(frame[6..8]);
    }

    public string ParseSkyCatReadback(string reply)
    {
        if (Key == "FIXED_EDGE")
        {
            int range = Ic705 ? (Query[2] >> 4) * 10 + (Query[2] & 15) : Query[2];
            string prefix = $"RANGE={range};EDGE={Query[3]};LOWER=";
            if (!reply.StartsWith(prefix, StringComparison.Ordinal))
                throw new IOException("Fixed-edge readback selector mismatch.");
            string[] edges = reply[prefix.Length..].Split(";UPPER=", StringSplitOptions.None);
            if (edges.Length != 2) throw new IOException("Invalid fixed-edge readback.");
            return Decode(Encode(string.Join(" ", edges)));
        }
        if (Key == "CW_PITCH") return ParseCwPitchReadback(reply);
        if (Key == "RF_GAIN") return Decode(Encode(reply));
        string field = SkyCatRead.Split(' ')[^1] + "=";
        if (!reply.StartsWith(field, StringComparison.Ordinal))
            throw new IOException("Scope readback field mismatch.");
        return Decode(Encode(reply[field.Length..]));
    }
}
