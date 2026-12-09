using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using SkyRoof.Remote.Ipc;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.Remote.Dsp;

internal static class TelemetryFrameReparse
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task<long> RunAsync(string archive, string destination, string? definitionPath, CancellationToken token)
    {
        string? definitionJson = definitionPath is null ? null : await File.ReadAllTextAsync(definitionPath, token);
        return await RunJsonAsync(archive, destination, definitionJson, token);
    }

    internal static async Task<long> RunJsonAsync(string archive, string destination, string? definitionJson, CancellationToken token)
    {
        using var attempt = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(archive, "attempt.json"), token));
        string profileJson = attempt.RootElement.GetProperty("profile").GetString() ?? throw new InvalidDataException("Missing replay profile.");
        var profile = JsonParser.Default.Parse<TelemetryRxConfiguration>(profileJson);
        if (!string.IsNullOrWhiteSpace(definitionJson))
        {
            var route = TelemetryPayloadRoute.Parse(definitionJson);
            if (!route.Definition.Norad.Contains(profile.NoradId))
                throw new InvalidDataException("Telemetry definition does not include the archived NORAD ID.");
            profile.PayloadDefinitionJson = definitionJson;
            profile.PayloadProtocolVersion = route.Version ?? "";
        }
        string source = Path.Combine(archive, "raw-frames.jsonl");
        if (!File.Exists(source)) source = Path.Combine(archive, "frames.jsonl");
        string staging = destination + ".partial-" + Guid.NewGuid().ToString("N");
        try
        {
            long count = await WriteFramesAsync(source, staging, profile, token);
            token.ThrowIfCancellationRequested();
            File.Move(staging, destination, overwrite: false);
            return count;
        }
        finally
        {
            if (File.Exists(staging)) File.Delete(staging);
        }
    }

    private static async Task<long> WriteFramesAsync(string source, string staging, TelemetryRxConfiguration profile,
        CancellationToken token)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(input);
        await using var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        await using var writer = new StreamWriter(output);
        long index = 0;
        while (await reader.ReadLineAsync(token) is string line)
        {
            token.ThrowIfCancellationRequested();
            var result = ParseLine(line, profile, index++);
            await writer.WriteLineAsync(result.ToJsonString(Json).AsMemory(), token);
        }
        return index;
    }

    private static JsonObject ParseLine(string line, TelemetryRxConfiguration profile, long index)
    {
        var raw = JsonNode.Parse(line) as JsonObject ?? throw new InvalidDataException("Invalid archived frame.");
        if (raw["noradId"]?.GetValue<int>() != profile.NoradId)
            throw new InvalidDataException("Archived frame NORAD ID differs from replay profile.");
        if (!Enum.TryParse<Framing>(raw["framing"]?.GetValue<string>(), out var framing) || !Enum.IsDefined(framing))
            throw new InvalidDataException("Unknown archived framing.");
        var frame = new Frame
        {
            Bytes = Convert.FromHexString(raw["hex"]?.GetValue<string>() ?? throw new InvalidDataException("Missing frame HEX.")),
            Framing = framing,
            CrcValid = raw["crcValid"]?.GetValue<bool>()
        };
        var parsed = TelemetryFrameFields.Read(profile, frame, raw["innerTransport"]?.GetValue<bool>() == true);
        raw["frameIndex"] ??= JsonValue.Create(index);
        raw["payloadStatus"] = parsed.Status;
        raw["parserId"] = parsed.ParserId;
        raw["parserVersion"] = parsed.ParserVersion;
        raw["protocolVersion"] = parsed.ProtocolVersion;
        raw["packetLayout"] = parsed.PacketLayout;
        raw["packetType"] = JsonSerializer.SerializeToNode(parsed.PacketType, Json);
        raw["fields"] = JsonSerializer.SerializeToNode(parsed.Fields, Json);
        raw["reparsedUtc"] = DateTimeOffset.UtcNow.ToString("O");
        // Media assembly requires a separate session and is not reproduced by field-only reparse.
        raw.Remove("aricaPacket");
        raw.Remove("aricaMessage");
        return raw;
    }
}
