using System.Globalization;

namespace SkyRoof.Remote.Foundation.IcomLan;

public sealed partial record IcomRadioParameter
{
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
