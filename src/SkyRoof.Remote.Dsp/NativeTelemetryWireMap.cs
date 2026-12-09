using System.Buffers.Binary;
using SkyRoof.Telemetry;

namespace SkyRoof.Remote.Dsp;

// Positions are MSB-first within decoded link-layer bytes, not over-the-air symbols.
// Multiple spans preserve disjoint 12-bit little-endian members and derived dependencies.
internal sealed record TelemetryBitSpan(int BitOffset, int BitLength);
internal static class NativeTelemetryWireMap
{
    private static TelemetryBitSpan B(int at, int bytes = 1) => new(at * 8, bytes * 8);
    private static TelemetryBitSpan S(int at, int bit, int width) => new(at * 8 + bit, width);

    internal static TelemetryBitSpan[] Locate(string source, string name, byte[] bytes)
    {
        TelemetryBitSpan[] spans = source switch
        {
            "unne1b" => Unne(name, bytes),
            "funcube1" => Funcube(name),
            "asrtu1-transfer" => Transfer(name),
            "asrtu1-space-packet" => Space(name),
            "ax25-header" => name == "AX.25 address" ? [B(0, 14)] : [],
            "geoscan-header" => Geoscan(name, bytes),
            "arica2" => Arica(name, bytes),
            _ => []
        };
        return spans.All(span => span.BitOffset >= 0 && span.BitLength > 0 &&
            (long)span.BitOffset + span.BitLength <= (long)bytes.Length * 8) ? spans : [];
    }

    private static readonly string[] Sensors = ["Panel A", "Panel B", "Panel C", "Panel D", "Panel E", "EPS", "TX", "TX2", "RX", "CPU"];
    private static readonly string[] Power = ["Panel A power", "Panel B power", "Panel C power", "Panel D power"];
    private static readonly string[] Levels = ["Peak signal", "Mean noise", "Last command signal", "Last command noise"];
    private static readonly string[] Deployment = ["V1 open circuit", "V1", "I1", "I1 peak", "R1", "V2 open circuit", "V2", "R2"];
    private static readonly string[] Channels = ["SPA", "SPB", "SPC", "SPD", "BAT", "BUS", "BATP", "BATN", "CPU", "Payload"];

    private static TelemetryBitSpan[] Unne(string name, byte[] bytes)
    {
        if (bytes.Length == 0) return [];
        if (name == "Packet type") return [S(0, 0, 4)];
        if (name == "Satellite clock (seconds since boot)") return [B(1, 4)];
        return (bytes[0] >> 4) switch
        {
            1 => UnnePower(name),
            2 => NamedByte(name, Sensors.Select(x => "Temperature " + x), 5),
            3 => UnneStatus(name),
            5 => NamedByte(name, Sensors.Select(x => "Minimum " + x).Concat(Sensors.Select(x => "Maximum " + x)), 5),
            6 => name switch
            {
                "Sun sensor intervals" => [B(1, 12)], "Sun sensor readings" => [B(13, 96)],
                "Sun sensor peak values" => [B(109, 16)], "Sun sensor status" => [B(125, 8)], _ => []
            },
            8 => UnneDeployment(name),
            9 => UnneChannels(name),
            10 => name switch { "Game week" => [B(5)], "Game status" => [B(6)], "Game data (8 bytes)" => [B(7, 8)], _ => [] },
            12 => name switch
            {
                "Spacecraft address" => [B(5, 2)], "TLE epoch (raw)" => [B(15, 4)],
                "Latitude (raw)" => [B(55, 2)], "Longitude (raw)" => [B(57, 2)], "Altitude (raw)" => [B(59, 2)], _ => []
            },
            14 => name switch
            {
                "Time series variable" => [B(5)], "Time series" or "Minimum / maximum raw" => [B(6, 30)],
                "First / latest samples" => [B(6), B(35)], _ => []
            },
            15 => name == "CODEC2 subframe index" ? [B(1)] : [],
            _ => []
        };
    }

    private static TelemetryBitSpan[] NamedByte(string name, IEnumerable<string> names, int start)
    {
        int index = Array.IndexOf(names.ToArray(), name);
        return index < 0 ? [] : [B(start + index)];
    }

    private static TelemetryBitSpan[] UnnePower(string name)
    {
        if (Power.Contains(name)) return NamedByte(name, Power, 5);
        if (Levels.Contains(name)) return NamedByte(name, Levels, 25);
        return name switch
        {
            "Instant panel power" => [B(9, 2)],
            "VBUS1" => [S(11, 0, 4), B(12)],
            "VBAT1" => [S(11, 4, 4), B(14)],
            "VCPU" => [B(13), S(16, 0, 4)],
            "VBUS2" => [B(15), S(16, 4, 4)],
            "VBUS3" => [S(17, 0, 4), B(18)],
            "VBAT2" => [S(17, 4, 4), B(20)],
            "IBAT" => [S(19, 4, 4), B(22)],
            "ICPU" => [B(21), S(24, 0, 4)],
            "Payload current" => [B(23), S(24, 4, 4)],
            _ => []
        };
    }

    private static TelemetryBitSpan[] UnneStatus(string name) => name switch
    {
        "Uptime" => [B(5, 4)], "CPU runs" => [B(9, 2)], "Payload starts" => [B(11)],
        "Antenna deploy attempts" => [B(12)], "Repeater starts" => [B(13)],
        "Payload failures" => [S(14, 0, 4)], "Last reset reason" => [S(14, 4, 4)],
        "Transponder mode" => [S(15, 4, 4)], "Antenna deployment status" => [B(17)], _ => []
    };

    private static TelemetryBitSpan[] UnneDeployment(string name)
    {
        int index = Array.IndexOf(Deployment, name);
        if (index >= 0) return [B(1 + index * 2, 2)];
        return name switch { "Deployment time" => [B(17, 4)], "Deployment states" => [B(23, 6)], _ => [] };
    }

    private static TelemetryBitSpan[] UnneChannels(string name)
    {
        foreach (var (channel, index) in Channels.Select((channel, index) => (channel, index)))
        {
            if (name == channel + " instant V") return [B(1 + index * 12, 2)];
            if (name == channel + " instant I") return [B(3 + index * 12, 2)];
            if (name == channel + " mean P") return [B(5 + index * 12, 2)];
        }
        return [];
    }

    private static readonly string[] FuncubeWords = ["Solar panel 1 voltage (raw)", "Solar panel 2 voltage (raw)", "Solar panel 3 voltage (raw)",
        "Solar photocurrent (raw)", "Battery voltage (raw)", "System current (raw)", "Reboot count", "Software error count"];
    private static readonly string[] FuncubeBytes = ["Boost converter 1 temperature (raw)", "Boost converter 2 temperature (raw)",
        "Boost converter 3 temperature (raw)", "Battery temperature (raw)", "5V latch-up count", "3.3V latch-up count", "Reset cause (raw)", "MPPT mode (raw)"];

    private static TelemetryBitSpan[] Funcube(string name)
    {
        int word = Array.IndexOf(FuncubeWords, name);
        if (word >= 0) return [B(1 + word * 2, 2)];
        if (FuncubeBytes.Contains(name)) return NamedByte(name, FuncubeBytes, 17);
        return name switch
        {
            "Satellite" => [S(0, 0, 2)], "Frame type" => [S(0, 2, 6)], "Frame header" => [B(0)],
            "Sequence number" => [B(50, 3)], "Eclipse" => [S(55, 3, 1)], "Safe mode" => [S(55, 4, 1)], _ => []
        };
    }

    private static TelemetryBitSpan[] Transfer(string name) => name switch
    {
        "Version" => [S(0, 0, 2)], "Spacecraft ID" => [S(0, 2, 10)], "Virtual channel" => [S(1, 4, 3)],
        "OCF present" => [S(1, 7, 1)], "Master frame count" => [B(2)], "Virtual channel frame count" => [B(3)],
        "First header pointer" => [B(4)], _ => []
    };
    private static TelemetryBitSpan[] Space(string name) => name switch
    {
        "Version" => [S(0, 0, 3)], "APID" => [S(0, 5, 11)], "Sequence" => [S(2, 2, 14)],
        "Packet bytes declared" => [B(4, 2)], "Packet type" => [S(0, 3, 1)], _ => []
    };

    private static TelemetryBitSpan[] Geoscan(string name, byte[] bytes)
    {
        if (name == "AX.25 address") return [B(0, 14)];
        if (bytes.Length < 8) return [];
        bool v2 = bytes[0] is not (1 or 2) && bytes.Length >= 69 &&
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(5)) == 0x6F6B6F31;
        return name switch
        {
            "Satellite" => [B(0)], "Frame type" => v2 ? [B(5, 4)] : [B(3, 2)],
            "Picture" => [B(13, 2)], "Data length" => v2 ? [] : [B(2)],
            "Image offset" => v2 ? [B(9, 4)] : [B(5, 3)],
            "Markers" => Markers(bytes, v2 ? 15 : 8, v2 ? 54 : bytes[2] - 6), _ => []
        };
    }

    private static TelemetryBitSpan[] Markers(byte[] bytes, int start, int length)
    {
        int end = Math.Min(bytes.Length, start + length);
        var spans = new List<TelemetryBitSpan>();
        if (end - start < 2) return [];
        if (bytes[start] == 0xff && bytes[start + 1] == 0xd8) spans.Add(B(start, 2));
        for (int offset = start; offset + 1 < end; offset++)
            if (bytes[offset] == 0xff && bytes[offset + 1] == 0xd9) { spans.Add(B(offset, 2)); break; }
        return spans.ToArray();
    }

    private static TelemetryBitSpan[] Arica(string name, byte[] bytes) => name switch
    {
        "Command ID" => [S(0, 1, 7)], "Image packet ID" => [S(1, 0, 11)],
        "Image data" => [B(3, 97)], "Destination" => [B(0, 6)],
        "Message text" when bytes.Length > 16 => [B(16, bytes.Length - 16)], _ => []
    };

    internal static IEnumerable<(string Name, string Value)> DescribeArica(byte[] bytes)
    {
        if (Arica2Protocol.TryReadImagePacket(bytes, out int command, out int packet))
        {
            yield return ("Command ID", command.ToString());
            yield return ("Image packet ID", packet.ToString());
            yield return ("Image data", Convert.ToHexString(bytes.AsSpan(3)));
        }
        else if (Arica2MessageDecoder.Decode(bytes) is { } message)
        {
            yield return ("Destination", message.Destination);
            yield return ("Message text", message.Text);
        }
    }
}
