using System.Buffers.Binary;

namespace SkyRoof.Remote.Foundation.Signals;

public enum ReplayIqEncoding { Cf32, Cs16, Cu8, RealIf16, RealIf32 }

public sealed record ReplayIqFormat(int SampleRate, ReplayIqEncoding Encoding,
    bool BigEndian = false, bool SwapIq = false)
{
    public bool IsRealIf => Encoding is ReplayIqEncoding.RealIf16 or ReplayIqEncoding.RealIf32;
    public int BytesPerSample => Encoding switch
    {
        ReplayIqEncoding.Cf32 => 8,
        ReplayIqEncoding.Cs16 => 4,
        ReplayIqEncoding.Cu8 or ReplayIqEncoding.RealIf16 => 2,
        ReplayIqEncoding.RealIf32 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(Encoding))
    };
}

/// <summary>Reads complex samples from a seekable recording without buffering its contents.</summary>
public sealed class ReplayIqReader : IReplayIqSource
{
    private readonly FileStream _stream;
    private readonly long _dataOffset;
    private readonly byte[] _buffer = new byte[32768];
    private readonly float[]? _realIf;
    public ReplayIqFormat Format { get; }
    public ReplayRecordingMetadata Metadata { get; }
    public long SampleCount { get; }
    public long Position { get; private set; }

    private ReplayIqReader(FileStream stream, ReplayIqFormat format, long offset, long bytes, ReplayRecordingMetadata? metadata = null)
    {
        if (format.SampleRate <= 0 || bytes < 0 || bytes % format.BytesPerSample != 0)
            throw new InvalidDataException("Invalid IQ recording geometry.");
        _stream = stream;
        Format = format;
        Metadata = metadata ?? ReplayRecordingMetadata.Read(stream.Name);
        _dataOffset = offset;
        if (format.IsRealIf) _realIf = new float[_buffer.Length / format.BytesPerSample + 2 * ReplayRealIf.Half];
        SampleCount = bytes / format.BytesPerSample;
        stream.Position = offset;
    }

    public static ReplayIqReader Open(string path, string format, int sampleRate, bool bigEndian = false, bool swapIq = false, string? metadataJson = null) =>
        format.ToLowerInvariant() switch
        {
            "wave" => OpenWave(path, swapIq, metadataJson),
            "real-if" => OpenWave(path, swapIq, metadataJson, realIf: true),
            "sigmf" => OpenSigMf(path, metadataJson, swapIq),
            "cf32" => OpenRaw(path, new(sampleRate, ReplayIqEncoding.Cf32, bigEndian, swapIq), ReplayRecordingMetadata.Read(path, metadataJson)),
            "cs16" => OpenRaw(path, new(sampleRate, ReplayIqEncoding.Cs16, bigEndian, swapIq), ReplayRecordingMetadata.Read(path, metadataJson)),
            "cu8" => OpenRaw(path, new(sampleRate, ReplayIqEncoding.Cu8, bigEndian, swapIq), ReplayRecordingMetadata.Read(path, metadataJson)),
            _ => throw new ArgumentException("Unknown replay recording format.")
        };

    public static ReplayIqReader OpenSigMf(string path, string? metadataJson = null, bool swapIq = false)
    {
        var (format, metadata) = ReplaySigMf.Parse(path, metadataJson, swapIq);
        return OpenRaw(path, format, metadata);
    }

    public static ReplayIqReader OpenRaw(string path, ReplayIqFormat format, ReplayRecordingMetadata? metadata = null)
    {
        var stream = File.OpenRead(path);
        try { return new ReplayIqReader(stream, format, 0, stream.Length, metadata); }
        catch { stream.Dispose(); throw; }
    }

    public static ReplayIqReader OpenWave(string path, bool swapIq = false, string? metadataJson = null, bool realIf = false)
    {
        var stream = File.OpenRead(path);
        try
        {
            using var header = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
            string container = FourCc(header);
            if (container is not ("RIFF" or "RF64")) throw new InvalidDataException("Expected RIFF or RF64 IQ WAV.");
            uint size32 = header.ReadUInt32();
            if (FourCc(header) != "WAVE") throw new InvalidDataException("Invalid WAVE header.");
            long data64 = -1;
            long end = container == "RF64" ? ReadRf64Extent(header, size32, out data64) : 8L + size32;
            if (end > stream.Length || end < stream.Position)
                throw new InvalidDataException("Invalid WAV extent.");
            ReplayIqFormat? format = null;
            long dataOffset = -1, dataBytes = 0;
            while (stream.Position + 8 <= end)
            {
                string tag = FourCc(header);
                uint chunkSize = header.ReadUInt32();
                long size = chunkSize == uint.MaxValue && container == "RF64"
                    ? tag == "data" && data64 >= 0 ? data64 : throw new InvalidDataException("Unsupported RF64 extended chunk.")
                    : chunkSize;
                long start = stream.Position;
                if (size > end - start || (size & 1) > end - start - size)
                    throw new InvalidDataException("Truncated WAV chunk.");
                long next = start + size + (size & 1);
                if (tag == "fmt ")
                {
                    if (size < 16) throw new InvalidDataException("Truncated WAV format.");
                    int codec = header.ReadUInt16(), channels = header.ReadUInt16();
                    int rate = header.ReadInt32();
                    uint byteRate = header.ReadUInt32();
                    int alignment = header.ReadUInt16(), bits = header.ReadUInt16();
                    var encoding = (codec, bits, realIf) switch
                    {
                        (3, 32, false) => ReplayIqEncoding.Cf32,
                        (1, 16, false) => ReplayIqEncoding.Cs16,
                        (3, 32, true) => ReplayIqEncoding.RealIf32,
                        (1, 16, true) => ReplayIqEncoding.RealIf16,
                        _ => throw new InvalidDataException("Expected Float32 or PCM16 WAV.")
                    };
                    format = new ReplayIqFormat(rate, encoding, SwapIq: swapIq);
                    if (channels != (realIf ? 1 : 2) || rate <= 0 || (realIf && rate != 48000) || alignment != format.BytesPerSample ||
                        byteRate != (long)rate * alignment)
                        throw new InvalidDataException("Invalid IQ WAV or 48 kHz mono real-IF geometry.");
                }
                else if (tag == "data" && dataOffset < 0)
                {
                    dataOffset = start;
                    dataBytes = size;
                }
                if (format is not null && dataOffset >= 0)
                    return new ReplayIqReader(stream, format, dataOffset, dataBytes, ReplayRecordingMetadata.Read(path, metadataJson));
                stream.Position = next;
            }
            throw new InvalidDataException("WAV format or data chunk is missing.");
        }
        catch { stream.Dispose(); throw; }
    }

    // EBU RF64: ds64 precedes fmt/data, with 64-bit RIFF and data extents.
    private static long ReadRf64Extent(BinaryReader header, uint size32, out long dataSize)
    {
        if (size32 != uint.MaxValue || FourCc(header) != "ds64")
            throw new InvalidDataException("RF64 requires a ds64 chunk.");
        long size = header.ReadUInt32(), start = header.BaseStream.Position;
        if (size < 28 || size > header.BaseStream.Length - start)
            throw new InvalidDataException("Invalid RF64 ds64 chunk.");
        ulong riff = header.ReadUInt64(), data = header.ReadUInt64();
        _ = header.ReadUInt64(); // Optional sample count; data geometry is authoritative.
        uint entries = header.ReadUInt32();
        if (28L + 12L * entries > size || riff > long.MaxValue - 8UL || data > long.MaxValue)
            throw new InvalidDataException("Invalid RF64 64-bit sizes.");
        dataSize = (long)data;
        header.BaseStream.Position = checked(start + size + (size & 1));
        return 8 + (long)riff;
    }

    private static string FourCc(BinaryReader reader) =>
        System.Text.Encoding.ASCII.GetString(reader.ReadBytes(4));

    public void Seek(long sample)
    {
        if (sample < 0 || sample > SampleCount) throw new ArgumentOutOfRangeException(nameof(sample));
        _stream.Position = checked(_dataOffset + sample * Format.BytesPerSample);
        Position = sample;
    }

    /// <returns>Complex sample count; destination contains interleaved Float32 I/Q.</returns>
    public int Read(Span<float> destination)
    {
        if ((destination.Length & 1) != 0) throw new ArgumentException("Expected I/Q pairs.", nameof(destination));
        if (_realIf is not null) return ReadRealIf(destination, _realIf);
        int width = Format.BytesPerSample;
        int count = (int)Math.Min(Math.Min(destination.Length / 2, _buffer.Length / width), SampleCount - Position);
        if (count == 0) return 0;
        _stream.ReadExactly(_buffer.AsSpan(0, count * width));
        int component = width / 2;
        for (int n = 0; n < count; n++)
        {
            float i = Decode(_buffer.AsSpan(n * width, component));
            float q = Decode(_buffer.AsSpan(n * width + component, component));
            destination[2 * n] = Format.SwapIq ? q : i;
            destination[2 * n + 1] = Format.SwapIq ? i : q;
        }
        Position += count;
        return count;
    }

    private int ReadRealIf(Span<float> destination, float[] padded)
    {
        int width = Format.BytesPerSample, half = ReplayRealIf.Half;
        int count = (int)Math.Min(Math.Min(destination.Length / 2, _buffer.Length / width - 2 * half), SampleCount - Position);
        if (count == 0) return 0;
        long first = Math.Max(0, Position - half);
        int lead = (int)(first - Position + half);
        int read = (int)(Math.Min(SampleCount, Position + count + half) - first);
        Array.Clear(padded, 0, count + 2 * half);
        _stream.Position = checked(_dataOffset + first * width);
        _stream.ReadExactly(_buffer.AsSpan(0, read * width));
        for (int n = 0; n < read; n++)
        {
            float value = Decode(_buffer.AsSpan(n * width, width));
            padded[lead + n] = float.IsFinite(value) ? value : 0;
        }
        var output = destination[..(count * 2)];
        ReplayRealIf.Convert(padded, output, Position);
        if (Format.SwapIq)
            for (int n = 0; n < output.Length; n += 2)
                (output[n], output[n + 1]) = (output[n + 1], output[n]);
        Position += count;
        return count;
    }

    private float Decode(ReadOnlySpan<byte> bytes) => Format.Encoding switch
    {
        ReplayIqEncoding.Cf32 or ReplayIqEncoding.RealIf32 => BitConverter.Int32BitsToSingle(Format.BigEndian
            ? BinaryPrimitives.ReadInt32BigEndian(bytes) : BinaryPrimitives.ReadInt32LittleEndian(bytes)),
        ReplayIqEncoding.Cs16 or ReplayIqEncoding.RealIf16 => (Format.BigEndian
            ? BinaryPrimitives.ReadInt16BigEndian(bytes) : BinaryPrimitives.ReadInt16LittleEndian(bytes)) / 32768f,
        ReplayIqEncoding.Cu8 => (bytes[0] - 127.5f) / 127.5f,
        _ => throw new InvalidOperationException()
    };

    public void Dispose() => _stream.Dispose();
}
