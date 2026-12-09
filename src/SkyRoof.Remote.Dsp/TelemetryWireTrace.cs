using System.Globalization;
using VE3NEA.SkyTlm.Telemetry;

namespace SkyRoof.Remote.Dsp;

internal sealed record TelemetryWireField(string Name, int? BitOffset, int? BitLength, string? RawValue, double? NumericValue);
internal sealed record TelemetryWireResult(string Status, TelemetryRecord? Record, IReadOnlyList<TelemetryWireField> WireFields);

/// <summary>Trace the pinned SkyTlm schema cursor using its BitReader and expression evaluator.
/// SkyTlm remains the authority for formatted values and layout semantics.</summary>
internal static class TelemetryWireTrace
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
    private sealed class ShortFrame : Exception { }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TelemetryDefinition, object> Validated = new();

    internal static TelemetryWireResult Read(TelemetryDefinition definition, byte[] bytes)
    {
        _ = Validated.GetValue(definition, value => { Validate(value); return new object(); });
        var cursor = new Cursor(definition, bytes);
        string? layout;
        try { layout = cursor.SelectLayout(); }
        catch (ShortFrame) { return new("partial", null, []); }
        if (layout is null) return new("unknown-packet", null, []);
        var record = TelemetryParser.Parse(definition, bytes);
        if (record is null) return new("unknown-packet", null, []);
        // Empty HADES BBS has a synthetic marker, not a set of transmitted BBS records.
        if (record.Layout == "bbs" && record.Fields.Count == 2 &&
            record.Fields.Any(field => field.Name == "bbs" && field.Value == "empty (No data)"))
            return new("fields-available", record, []);
        string status = "fields-available";
        try { cursor.Walk(EffectiveFields(definition, layout), ""); }
        catch (ShortFrame) { status = "partial"; }
        if (cursor.Fields.Count == 0 && record.Fields.Count == 0 && status != "partial") status = "unparsed";
        return new(status, record, cursor.Fields);
    }

    internal static void Validate(TelemetryDefinition definition)
    {
        if (definition.Norad is null || definition.Layouts is not { Count: > 0 })
            throw new InvalidDataException("Invalid telemetry definition.");
        if (!string.Equals(definition.BitOrder, "msb", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Unsupported telemetry bit order.");
        _ = LittleEndian(definition.Endian);
        foreach (var layout in definition.Layouts.Keys)
            foreach (var field in EffectiveFields(definition, layout)) ValidateField(field);
        if (definition.Default is { } name && !definition.Layouts.ContainsKey(name))
            throw new InvalidDataException("Default packet layout is missing.");
        if (definition.Dispatch is { } dispatch &&
            (!definition.Layouts.ContainsKey("_header") || dispatch.Cases is null ||
             dispatch.Cases.Values.Any(name => !definition.Layouts.ContainsKey(name))))
            throw new InvalidDataException("Invalid telemetry dispatch.");
    }

    private static void ValidateField(FieldDef field)
    {
        if (field is null || field.Pos < 0 || field.Skip < 0 || field.Repeat?.Count < 0)
            throw new InvalidDataException("Invalid field geometry.");
        if (field.Endian is { } endian) _ = LittleEndian(endian);
        if (field.IsGroup)
        {
            foreach (var child in field.Fields ?? []) ValidateField(child);
            return;
        }
        if (field.IsComputed) return;
        int bits = field.WidthBits;
        string type = field.Type?.ToLowerInvariant() ?? throw new InvalidDataException("Missing field type.");
        if (type is not ("uint" or "int" or "bool" or "float" or "str" or "bytes") ||
            bits <= 0 || (type is "str" or "bytes" ? bits % 8 != 0 : bits > 64) ||
            (type == "float" && bits is not (32 or 64)))
            throw new NotSupportedException($"Unsupported field type or width: {field.Name}");
    }

    private static List<FieldDef> EffectiveFields(TelemetryDefinition definition, string name)
    {
        var chain = new Stack<LayoutDef>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? current = name;
        while (current is not null)
        {
            if (!seen.Add(current) || !definition.Layouts.TryGetValue(current, out var layout) || layout?.Fields is null)
                throw new InvalidDataException("Invalid layout inheritance.");
            chain.Push(layout);
            current = layout.Extends;
        }
        return chain.SelectMany(layout => layout.Fields).ToList();
    }

    private static bool LittleEndian(string endian) => endian.ToLowerInvariant() switch
    {
        "le" => true, "be" => false, _ => throw new InvalidDataException("Invalid telemetry byte order.")
    };

    private sealed class Cursor
    {
        private readonly BitReader _reader;
        private readonly TelemetryDefinition _definition;
        internal Cursor(TelemetryDefinition definition, byte[] bytes)
        {
            _definition = definition;
            _reader = new(bytes);
        }
        private readonly Dictionary<string, double> _raw = new(StringComparer.Ordinal);
        internal List<TelemetryWireField> Fields { get; } = [];

        private double Lookup(string key, double? x) => key == "x" && x.HasValue ? x.Value :
            _raw.TryGetValue(key, out var value) ? value : throw new KeyNotFoundException($"Unknown field: {key}");

        internal string? SelectLayout()
        {
            if (_definition.Dispatch is not { } dispatch)
                return _definition.Default ?? _definition.Layouts.Keys.Single(name => !name.StartsWith('_'));
            foreach (var field in EffectiveFields(_definition, "_header"))
            {
                Move(field);
                Need(field.WidthBits);
                long value = (long)_reader.ReadUInt(field.WidthBits, LittleEndian(field.Endian ?? _definition.Endian));
                if (field.Name != dispatch.Field) continue;
                return dispatch.Cases.TryGetValue(value.ToString(Ci), out var layout) ? layout : null;
            }
            throw new InvalidDataException("Dispatch field is missing.");
        }

        internal void Walk(IEnumerable<FieldDef> fields, string suffix)
        {
            // Dispatch has its own cursor, while each packet layout starts at bit zero.
            if (_raw.Count == 0 && Fields.Count == 0 && _reader.BitPos != 0 && !_walking)
                _reader.SeekBits(0);
            _walking = true;
            foreach (var field in fields)
            {
                if (field.If is { } condition && ExprEvaluator.Eval(condition, key => Lookup(key, null)) == 0) continue;
                if (field.Repeat is { } repeat) Repeat(field, suffix, repeat);
                else Element(field, suffix);
            }
        }
        private bool _walking;

        private void Repeat(FieldDef field, string suffix, RepeatSpec repeat)
        {
            for (int i = 0; repeat.Count is int count ? i < count : _reader.BitPos < _reader.BitLength; i++)
            {
                int start = _reader.BitPos, emitted = Fields.Count;
                _raw["i"] = i;
                string index = field.IndexExpr is { } expression
                    ? ((long)ExprEvaluator.Eval(expression, key => Lookup(key, null))).ToString(Ci) : i.ToString(Ci);
                try { Element(field, suffix + index); }
                catch (ShortFrame) when (repeat.UntilEof)
                {
                    _reader.SeekBits(start);
                    Fields.RemoveRange(emitted, Fields.Count - emitted);
                    throw;
                }
                if (repeat.UntilEof && _reader.BitPos == start) break;
            }
        }

        private void Need(int bits)
        {
            if (bits > _reader.BitLength - _reader.BitPos) throw new ShortFrame();
        }

        private void Move(FieldDef field)
        {
            long position = field.Pos is int at ? (long)at * 8 :
                field.Skip is int skip ? _reader.BitPos + (long)skip * 8 : _reader.BitPos;
            if (position > _reader.BitLength) throw new ShortFrame();
            _reader.SeekBits((int)position);
        }

        private void Element(FieldDef field, string suffix)
        {
            Move(field);
            if (field.IsGroup) { Walk(field.Fields ?? [], suffix); return; }
            string name = field.Name + suffix;
            if (field.IsComputed)
            {
                double value = ExprEvaluator.Eval(field.Expr ?? "", key => Lookup(key, null));
                _raw[name] = value;
                if (!field.Hidden) Fields.Add(new(name, null, null, null, Finite(value)));
                return;
            }
            int offset = _reader.BitPos, bits = field.WidthBits;
            Need(bits);
            bool le = LittleEndian(field.Endian ?? _definition.Endian);
            var wire = ReadWire(field, bits, le);
            if (wire.Number is double number) _raw[name] = number;
            if (field.Hidden) return;
            double? numeric = Calibrated(field, wire);
            Fields.Add(new(name, offset, bits, wire.Text, numeric));
        }

        private sealed record Wire(string Text, double? Number, string? IntegerKey = null);
        private Wire ReadWire(FieldDef field, int bits, bool le)
        {
            switch (field.Type.ToLowerInvariant())
            {
                case "int":
                    long signed = _reader.ReadInt(bits, le);
                    return new(signed.ToString(Ci), signed, signed.ToString(Ci));
                case "uint": case "bool":
                    ulong unsigned = _reader.ReadUInt(bits, le);
                    return new(unsigned.ToString(Ci), unsigned, unchecked((long)unsigned).ToString(Ci));
                case "float":
                    double value = _reader.ReadFloat(bits, le);
                    return new(value.ToString("R", Ci), value);
                case "str": return new(_reader.ReadAscii(bits / 8), null);
                case "bytes": return new(Convert.ToHexString(_reader.ReadBytes(bits / 8)), null);
                default: throw new NotSupportedException(field.Type);
            }
        }

        private double? Calibrated(FieldDef field, Wire wire)
        {
            if (wire.Number is not double value || field.Type.Equals("bool", StringComparison.OrdinalIgnoreCase) ||
                field.Transform is not null || (wire.IntegerKey is { } key &&
                (field.Enum?.ContainsKey(key) == true || field.Special?.ContainsKey(key) == true))) return null;
            double numeric = field.Expr is { } expression ? ExprEvaluator.Eval(expression, key => Lookup(key, value)) :
                value * (field.Scale ?? 1) + (field.Offset ?? 0);
            return Finite(numeric);
        }
        private static double? Finite(double value) => double.IsFinite(value) ? value : null;
    }
}
