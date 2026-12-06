using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SkyRoof.SSTV;

internal sealed record SstvExchangeCaption(string Text, float X, float Y, float Size, string Color, int? Opacity = null);
internal sealed record SstvExchangeTemplate(string ModeName, SstvExchangeCaption[] Layers,
    string Call, bool Cw, bool Fsk, string? Style, SstvGraphicLayer[]? Graphics = null);

// Percent coordinates refer to the full output raster. Stroke zero means fill.
public sealed record SstvGraphicLayer
{
    public string Kind { get; set; } = "rectangle";
    public float X { get; set; } = 10;
    public float Y { get; set; } = 10;
    public float Width { get; set; } = 25;
    public float Height { get; set; } = 20;
    public string Color { get; set; } = "#ffffff";
    public int Opacity { get; set; } = 255;
    public float Stroke { get; set; }
    public string? KeyColor { get; set; }
    public int KeyTolerance { get; set; }
    [System.ComponentModel.Browsable(false)]
    public byte[]? Png { get; set; }

    public override string ToString() => Kind + " (" + X + ", " + Y + ")";

    internal static bool ValidAll(SstvGraphicLayer[]? layers) => layers == null ||
        (layers.Length <= 16 && layers.All(x => x != null && x.Valid()) &&
        layers.Sum(x => (long)(x.Png?.Length ?? 0)) <= 1024 * 1024);

    private bool Valid() => Kind is "rectangle" or "ellipse" or "line" or "image" &&
        Percent(X, 0, 100) && Percent(Y, 0, 100) && Percent(Width, 1, 100) &&
        Percent(Height, 1, 100) && Percent(Stroke, 0, 10) && Opacity is >= 0 and <= 255 &&
        Hex(Color) && (KeyColor == null || Hex(KeyColor)) && KeyTolerance is >= 0 and <= 255 &&
        (Kind == "image" ? IsPng(Png) : Png == null);

    private static bool Percent(float v, float min, float max) => float.IsFinite(v) && v >= min && v <= max;
    private static bool Hex(string? value) => value is { Length: 7 } && value[0] == '#' && value[1..].All(Uri.IsHexDigit);
    private static bool IsPng(byte[]? data) => data is { Length: >= 24 } &&
        data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4)) is > 0 and <= 320 &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20, 4)) is > 0 and <= 320;
}
internal sealed record SstvExchangePicture(string Name, string Mime, byte[] Data);
internal sealed record SstvExchange(int Schema, string Name, SstvExchangeTemplate? Template, SstvExchangePicture? Picture)
{
    internal const int MaxFile = 24 * 1024 * 1024;
    private const int MaxPicture = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static SstvExchange Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxFile) throw new InvalidDataException("SSTV exchange exceeds 24 MiB.");
        var value = JsonSerializer.Deserialize<SstvExchange>(stream, Json)
            ?? throw new InvalidDataException("Empty SSTV exchange.");
        value.Validate();
        return value;
    }

    internal static SstvExchange Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxFile) throw new InvalidDataException("SSTV exchange exceeds 24 MiB.");
        var value = JsonSerializer.Deserialize<SstvExchange>(data, Json)
            ?? throw new InvalidDataException("Empty SSTV exchange.");
        value.Validate();
        return value;
    }

    internal byte[] Serialize()
    {
        Validate();
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        if (data.Length > MaxFile) throw new InvalidDataException("SSTV exchange exceeds 24 MiB.");
        return data;
    }

    internal void Write(string path) => File.WriteAllBytes(path, Serialize());

    private void Validate()
    {
        if (Schema != 1 || string.IsNullOrWhiteSpace(Name) || (Template is null && Picture is null))
            throw new InvalidDataException("Unsupported SSTV exchange.");
        if (Picture is { } picture && (picture.Data is not { Length: > 0 and <= MaxPicture } ||
            string.IsNullOrWhiteSpace(picture.Name)))
            throw new InvalidDataException("Invalid SSTV exchange picture.");
        if (Template is { } template) ValidateTemplate(template);
    }

    private static void ValidateTemplate(SstvExchangeTemplate template)
    {
        if (string.IsNullOrWhiteSpace(template.ModeName) || template.Call is null || template.Call.Length > 60 ||
            template.Style is not (null or "经典呼号" or "QSL 卡片" or "卫星横幅" or "纯图片") ||
            template.Layers is not { Length: 8 } || !SstvGraphicLayer.ValidAll(template.Graphics))
            throw new InvalidDataException("Invalid SSTV exchange template.");
        for (int i = 0; i < template.Layers.Length; i++)
        {
            var item = template.Layers[i];
            if (item is null || item.Text is null || item.Text.Length > (i < 2 ? 60 : 512) ||
                !float.IsFinite(item.X) || item.X is < 0 or > 99 ||
                !float.IsFinite(item.Y) || item.Y is < 0 or > 99 ||
                !float.IsFinite(item.Size) || item.Size is < 2 or > 25 ||
                item.Color is not { Length: 7 } || item.Color[0] != '#' ||
                !item.Color[1..].All(Uri.IsHexDigit) || item.Opacity is < 0 or > 255)
                throw new InvalidDataException("Invalid or non-portable SSTV caption.");
        }
    }
}
