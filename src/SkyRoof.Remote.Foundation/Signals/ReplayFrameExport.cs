using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SkyRoof.Remote.Foundation.Signals;

public sealed record ReplayFrameExportCount(long Written, long Skipped);

public static class ReplayFrameExport
{
    public static string Extension(string format) => format switch
    {
        "kiss" => ".kiss", "pcap" => ".pcap", "hex" => ".txt", "csv" => ".csv",
        _ => throw new ArgumentException("Unsupported frame export format.")
    };

    public static async Task<ReplayFrameExportCount> RunAsync(string source, string destination, string format, CancellationToken token)
    {
        _ = Extension(format);
        string staging = destination + ".partial-" + Guid.NewGuid().ToString("N");
        try
        {
            var counts = await WriteAsync(source, staging, format, token);
            token.ThrowIfCancellationRequested();
            File.Move(staging, destination, overwrite: false);
            return counts;
        }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }

    private static async Task<ReplayFrameExportCount> WriteAsync(string source, string destination, string format, CancellationToken token)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(input);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        if (format == "pcap") WritePcapHeader(writer);
        if (format == "csv") WriteText(writer, "frameIndex,recordingSeconds,capturedUtc,noradId,parserId,packetLayout,fieldId,name,value,unit,rawValue,bitOffset,bitLength\r\n");
        long written = 0, skipped = 0;
        while (await reader.ReadLineAsync(token) is string line)
        {
            token.ThrowIfCancellationRequested();
            using var document = JsonDocument.Parse(line);
            if (WriteFrame(writer, document.RootElement, format)) written++; else skipped++;
        }
        return new(written, skipped);
    }

    private static string Value(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "";

    private static bool WriteFrame(BinaryWriter writer, JsonElement row, string format)
    {
        string hex = Value(row, "hex");
        byte[] bytes = Convert.FromHexString(hex);
        if (format == "hex")
        {
            WriteText(writer, $"{Value(row, "frameIndex")}\t{Value(row, "recordingSeconds")}\t{Value(row, "framing")}\t{Value(row, "crcValid")}\t{hex}\r\n");
            return true;
        }
        if (format == "csv") return WriteCsv(writer, row);
        if (Value(row, "framing") != "AX25G3RUH" ||
            !row.TryGetProperty("crcValid", out var crc) || crc.ValueKind != JsonValueKind.True ||
            (row.TryGetProperty("innerTransport", out var inner) && inner.ValueKind == JsonValueKind.True)) return false;
        if (format == "kiss") { WriteKiss(writer, bytes); return true; }
        if (!DateTimeOffset.TryParse(Value(row, "capturedUtc"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var utc)) return false;
        long seconds = utc.ToUnixTimeSeconds();
        if (seconds < 0 || seconds > uint.MaxValue || bytes.Length > 65535) return false;
        writer.Write((uint)seconds);
        writer.Write((uint)((utc.UtcTicks - DateTimeOffset.FromUnixTimeSeconds(seconds).UtcTicks) / 10));
        writer.Write((uint)bytes.Length); writer.Write((uint)bytes.Length); writer.Write(bytes);
        return true;
    }

    private static bool WriteCsv(BinaryWriter writer, JsonElement row)
    {
        if (!row.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array || fields.GetArrayLength() == 0) return false;
        string[] prefix = ["frameIndex", "recordingSeconds", "capturedUtc", "noradId", "parserId", "packetLayout"];
        string[] keys = ["fieldId", "name", "value", "unit", "rawValue", "bitOffset", "bitLength"];
        foreach (var field in fields.EnumerateArray())
        {
            var values = prefix.Select(key => Value(row, key)).Concat(keys.Select(key => Value(field, key)));
            WriteText(writer, string.Join(",", values.Select(Csv)) + "\r\n");
        }
        return true;
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    private static void WriteText(BinaryWriter writer, string value) => writer.Write(Encoding.UTF8.GetBytes(value));

    private static void WritePcapHeader(BinaryWriter writer)
    {
        writer.Write(0xa1b2c3d4u); writer.Write((ushort)2); writer.Write((ushort)4);
        writer.Write(0u); writer.Write(0u); writer.Write(65535u);
        writer.Write(3u); // IANA LINKTYPE_AX25: decoded layer-2 packet, no fabricated RF FCS.
    }

    private static void WriteKiss(BinaryWriter writer, byte[] bytes)
    {
        writer.Write((byte)0xc0); writer.Write((byte)0);
        foreach (byte value in bytes)
        {
            switch (value)
            {
                case 0xc0: writer.Write((byte)0xdb); writer.Write((byte)0xdc); break;
                case 0xdb: writer.Write((byte)0xdb); writer.Write((byte)0xdd); break;
                default: writer.Write(value); break;
            }
        }
        writer.Write((byte)0xc0);
    }
}
