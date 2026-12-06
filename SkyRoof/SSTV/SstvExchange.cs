using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SkyRoof.SSTV;

internal sealed record SstvExchangeCaption(string Text, float X, float Y, float Size, string Color, int? Opacity = null);
internal sealed record SstvExchangeTemplate(string ModeName, SstvExchangeCaption[] Layers,
    string Call, bool Cw, bool Fsk, string? Style);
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
            template.Layers is not { Length: 8 })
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
