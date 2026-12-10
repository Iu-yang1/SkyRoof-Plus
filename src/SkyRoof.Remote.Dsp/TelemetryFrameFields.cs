using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SkyRoof.Remote.Ipc;
using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Deframing;
using VE3NEA.SkyTlm.Telemetry;

namespace SkyRoof.Remote.Dsp;

internal sealed record TelemetryParsedField(string Name, string Value, string FieldId, string Source)
{
    public string? Unit { get; init; }
    public double? NumericValue { get; init; }
    public string? RawValue { get; init; }
    public int? BitOffset { get; init; }
    public int? BitLength { get; init; }
    public TelemetryBitSpan[] BitSpans { get; init; } = [];
}
internal sealed record TelemetryPayloadResult(string Status, TelemetryParsedField[] Fields,
    string? ParserId = null, string? ParserVersion = null, string? PacketLayout = null, int? PacketType = null)
{
    public string? ProtocolVersion { get; init; }
}

internal static class TelemetryFrameFields
{
    private static readonly Lazy<TelemetryRegistry> Registry = new(CreateRegistry);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TelemetryDefinition, DefinitionRevision> Revisions = new();
    private sealed record DefinitionRevision(string Hash);

    internal static TelemetryPayloadResult Read(TelemetryRxConfiguration config, Frame frame, bool inner,
        TelemetryDefinition? explicitDefinition = null)
    {
        if (frame.CrcValid == false) return new("crc-failed", []);
        try { return Interpret(config, frame, inner, explicitDefinition); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or FormatException or
            NotSupportedException or IOException or UnauthorizedAccessException or JsonException or
            KeyNotFoundException or IndexOutOfRangeException or ArithmeticException or InvalidDataException)
        {
            Serilog.Log.Warning(error, "Telemetry payload interpretation failed for NORAD {Norad} ({Framing})", config.NoradId, frame.Framing);
            return new("parser-error", []);
        }
    }

    private static TelemetryRegistry CreateRegistry()
    {
#if SKYROOF_REMOTE_DSP
        string? path = Environment.GetEnvironmentVariable("SKYROOF_TELEMETRY_REGISTRY");
        return string.IsNullOrWhiteSpace(path) ? new TelemetryRegistry() : new TelemetryRegistry(path);
#else
        return new TelemetryRegistry(Path.Combine(VE3NEA.Utils.GetUserDataFolder(), "TelemetryRegistry"));
#endif
    }

    private static TelemetryPayloadResult Interpret(TelemetryRxConfiguration config, Frame frame, bool inner,
        TelemetryDefinition? explicitDefinition)
    {
        if (explicitDefinition is not null)
        {
            if (!explicitDefinition.Norad.Contains(config.NoradId) || inner)
                return new("unparsed", []);
            return InterpretDefinition(explicitDefinition, frame, []);
        }
        if (config.PayloadDefinitionJson.Length > 0)
        {
            var route = TelemetryPayloadRoute.Parse(config.PayloadDefinitionJson);
            if (!route.Matches(config, frame, inner))
                return new("route-mismatch", [], route.Definition.Id) { ProtocolVersion = route.Version };
            return InterpretDefinition(route.Definition, frame, []) with { ProtocolVersion = route.Version };
        }
        var (source, headers, type) = NativeFields(config, frame, inner);
        var fields = headers.Select(f => NativeField(source, f.Name, f.Value, frame.Bytes)).ToArray();
        if (inner || (frame.Framing == Framing.HADES && TelemetryModem.IsUnne(config)))
            return new(fields.Length > 0 ? "fields-available" : "unparsed", fields, source, NativeRevision, PacketType: type);
        var candidates = Registry.Value.AllDefinitions.Where(definition => definition.Norad.Contains(config.NoradId) &&
            (definition.Id != "usp" || frame.Framing == Framing.USP)).ToArray();
        if (candidates.Length > 1) return new("ambiguous-definition", fields, source, NativeRevision, PacketType: type);
        var def = config.PayloadProtocolVersion.Length == 0 ? candidates.SingleOrDefault() : null;
        if (def?.Id == "usp" && frame.Framing != Framing.USP) def = null;
        if (Enum.TryParse<Framing>(config.Framing, true, out var expected) && expected != frame.Framing) def = null;
        if (def is not null) return InterpretDefinition(def, frame, fields);
        bool headerOnly = source is "ax25-header" or "geoscan-header" or "asrtu1-transfer";
        return new(fields.Length == 0 ? "unparsed" : headerOnly ? "header-only" : "fields-available", fields, source, NativeRevision, PacketType: type);
    }

    internal static IEnumerable<(string Parser, string Norad, string Layouts, string Evidence)> Coverage() =>
        Registry.Value.AllDefinitions.Select(definition => (definition.Id ?? "custom", string.Join(", ", definition.Norad),
            string.Join(", ", definition.Layouts.Keys), "Declared schema; RF validation separate"))
        .Concat(new (string, string, string, string)[]
        {
            ("unne1b", "UNNE-1B", "HADES native", "Recorded IQ regression"),
            ("funcube1", "39444", "AO40FEC", "Synthetic and recorded-frame checks"),
            ("asrtu1-transfer", Asrtu1Header.NoradId.ToString(CultureInfo.InvariantCulture), "CCSDS / space packet", "Header and transport checks"),
            ("arica2", "68796", "AX.25 media / message", "Recovery and protocol fixtures"),
            ("ax25-header", "Any", "AX.25 header", "Header only"),
            ("geoscan-header", "Any", "GEOSCAN header", "Header only")
        });

    private static string? NativeRevision => typeof(TelemetryFrameFields).Assembly.GetName().Version?.ToString();

    private static (string Source, IEnumerable<(string Name, string Value)> Fields, int? Type) NativeFields(
        TelemetryRxConfiguration config, Frame frame, bool inner)
    {
        if (inner)
            return config.NoradId == Asrtu1Header.NoradId
                ? ("asrtu1-space-packet", AsrtuTmShortKissTransport.DescribeSpacePacket(frame.Bytes), null)
                : ("unknown-inner", [], null);
        var bytes = frame.Bytes;
        if (config.NoradId == 68796 && frame.Framing == Framing.AX25G3RUH)
        {
            var arica = NativeTelemetryWireMap.DescribeArica(bytes).ToArray();
            if (arica.Length > 0) return ("arica2", arica, null);
        }
        return frame.Framing switch
        {
            Framing.HADES when TelemetryModem.IsUnne(config) =>
                ("unne1b", Unne1bTelemetry.Describe(bytes), bytes.Length > 0 && (bytes[0] & 15) == 12 ? bytes[0] >> 4 : null),
            Framing.AO40FEC when config.NoradId == 39444 =>
                ("funcube1", Funcube1Telemetry.Describe(bytes), bytes.Length == 256 ? bytes[0] & 63 : null),
            Framing.CCSDS when config.NoradId == Asrtu1Header.NoradId =>
                ("asrtu1-transfer", Asrtu1Header.Describe(bytes), null),
            Framing.GEOSCAN => ("geoscan-header", AddressFields(frame).Concat(GeoscanHeader.Describe(bytes)), null),
            Framing.AX25G3RUH => ("ax25-header", AddressFields(frame), null),
            _ => ("link-layer", [], null)
        };
    }

    private static IEnumerable<(string Name, string Value)> AddressFields(Frame frame)
    {
        if (Ax25Address.Describe(frame.Bytes) is { } address) yield return ("AX.25 address", address);
    }

    private static TelemetryPayloadResult InterpretDefinition(TelemetryDefinition def, Frame frame, TelemetryParsedField[] headers)
    {
        string id = def.Id ?? "custom";
        string revision = Revisions.GetValue(def, definition =>
            new DefinitionRevision(Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(def))))).Hash;
        var wire = TelemetryWireTrace.Read(def, frame.Bytes);
        if (wire.Record is not { } record)
            return new(wire.Status, headers, id, revision);
        var traces = wire.WireFields.GroupBy(field => field.Name).ToDictionary(group => group.Key, group => new Queue<TelemetryWireField>(group));
        var fields = record.Fields.Select(field =>
        {
            TelemetryWireField? trace = traces.TryGetValue(field.Name, out var queue) && queue.Count > 0 ? queue.Dequeue() : null;
            return DefinitionField(id, record.Layout, field, trace);
        }).ToArray();
        return new(wire.Status, [.. headers, .. fields], id, revision, record.Layout, record.Type);
    }

    private static TelemetryParsedField NativeField(string source, string name, string display, byte[] bytes)
    {
        string id = source + ":" + name;
        int separator = display.IndexOf(' ');
        string text = separator < 0 ? display : display[..separator];
        string unit = separator < 0 ? "" : display[(separator + 1)..].Trim();
        bool scalarUnit = unit is "" or "V" or "mV" or "A" or "mA" or "W" or "mW" or "°C" or "C" or "K" or
            "s" or "ms" or "Hz" or "kHz" or "MHz" or "dB" or "%" or "counts" or "raw";
        double? number = scalarUnit && double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) &&
            double.IsFinite(value) ? value : null;
        var spans = NativeTelemetryWireMap.Locate(source, name, bytes);
        return new(name, display, id, source)
        {
            Unit = number.HasValue ? unit : null, NumericValue = number, BitSpans = spans,
            BitOffset = spans.Length == 1 ? spans[0].BitOffset : null,
            BitLength = spans.Length == 1 ? spans[0].BitLength : null
        };
    }

    private static TelemetryParsedField DefinitionField(string id, string layout, TelemetryField field, TelemetryWireField? trace)
    {
        string display = field.Units.Length > 0 ? field.Value + " " + field.Units : field.Value;
        return new(field.Name, display, id + ":" + layout + ":" + field.Name, id)
        {
            Unit = field.Units, NumericValue = trace?.NumericValue, RawValue = trace?.RawValue,
            BitOffset = trace?.BitOffset, BitLength = trace?.BitLength,
            BitSpans = trace is { BitOffset: int start, BitLength: int length } ? [new(start, length)] : []
        };
    }

    internal static IEnumerable<(string Name, string Value)> Describe(TelemetryRxConfiguration config, Frame frame, bool inner) =>
        Read(config, frame, inner).Fields.Select(f => (f.Name, f.Value));
}
