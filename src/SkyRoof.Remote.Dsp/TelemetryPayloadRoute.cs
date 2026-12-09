using System.Collections.Concurrent;
using System.Text.Json;
using SkyRoof.Remote.Ipc;
using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Telemetry;

namespace SkyRoof.Remote.Dsp;

internal sealed record TelemetryPayloadRoute(TelemetryDefinition Definition, string? Framing, string? Transmitter,
    long? DownlinkHz, string? Version, bool InnerTransport)
{
    private static readonly ConcurrentDictionary<string, TelemetryPayloadRoute> Imported = new(StringComparer.Ordinal);

    internal static TelemetryPayloadRoute Parse(string json) => Imported.GetOrAdd(json, Read);

    private static TelemetryPayloadRoute Read(string json)
    {
        var definition = TelemetryDefinition.Parse(json);
        TelemetryWireTrace.Validate(definition);
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = document.RootElement;
        if (!root.TryGetProperty("skyroofRoute", out var route))
            return new(definition, null, null, null, null, false);
        string? StringValue(string key) => route.TryGetProperty(key, out var value) ? value.GetString() : null;
        long? frequency = route.TryGetProperty("downlinkHz", out var hz) ? hz.GetInt64() : null;
        bool inner = route.TryGetProperty("innerTransport", out var transport) && transport.GetBoolean();
        return new(definition, StringValue("framing"), StringValue("transmitter"), frequency, StringValue("version"), inner);
    }

    internal bool Matches(TelemetryRxConfiguration config, Frame frame, bool inner) =>
        Definition.Norad.Contains(config.NoradId) && InnerTransport == inner &&
        (Framing is null || string.Equals(Framing, frame.Framing.ToString(), StringComparison.OrdinalIgnoreCase)) &&
        (Transmitter is null || string.Equals(Transmitter, config.Transmitter, StringComparison.OrdinalIgnoreCase)) &&
        (DownlinkHz is null || DownlinkHz == config.DownlinkHz) &&
        (config.PayloadProtocolVersion.Length == 0 || string.Equals(Version, config.PayloadProtocolVersion, StringComparison.Ordinal));
}
