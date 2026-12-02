using System.Buffers.Binary;
using NAudio.Wave;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

// Only station-owned WAVs with known PCM16/CF32 geometry are repaired.
// A crashed process cannot run a WaveFileWriter disposal finalizer.
internal static class StationRecordingRecovery
{
    internal static string NextPath(string id)
    {
        var now = DateTime.UtcNow;
        while (true)
        {
            string stem = $"skyroof-{now:yyyyMMdd-HHmmss}-{id}";
            if (!Directory.EnumerateFiles(StationRecordingFiles.DirectoryPath, stem + "*.wav").Any())
                return Path.Combine(StationRecordingFiles.DirectoryPath, stem + ".wav");
            now = now.AddSeconds(1);
        }
    }

    internal static void RepairAll(ILogger logger)
    {
        if (!Directory.Exists(StationRecordingFiles.DirectoryPath)) return;
        foreach (var path in Directory.EnumerateFiles(StationRecordingFiles.DirectoryPath, "skyroof-*.wav"))
        {
            if (!StationRecordingFiles.IsStationFile(path)) continue;
            try
            {
                if (Repair(path)) logger.LogInformation("Recovered incomplete WAV {File}", Path.GetFileName(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { logger.LogWarning(ex, "Cannot recover WAV {File}", Path.GetFileName(path)); }
        }
    }

    internal static bool Repair(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (stream.Length < 44 || stream.Length > uint.MaxValue) return false;
        using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        if (reader.ReadUInt32() != 0x46464952) return false; // RIFF
        uint riff = reader.ReadUInt32();
        if (reader.ReadUInt32() != 0x45564157) return false;
        int align = 0;
        long fact = -1;
        while (stream.Position + 8 <= stream.Length && stream.Position < 4096)
        {
            uint tag = reader.ReadUInt32(), size = reader.ReadUInt32();
            long start = stream.Position;
            if (tag == 0x61746164) // data: final chunk in our writer
            {
                if (align == 0) return false;
                long bytes = (stream.Length - start) / align * align;
                if (riff == stream.Length - 8 && size == bytes && start + bytes == stream.Length) return false;
                stream.SetLength(start + bytes);
                WriteSize(stream, 4, checked((uint)(stream.Length - 8)));
                WriteSize(stream, start - 4, checked((uint)bytes));
                if (fact >= 0) WriteSize(stream, fact, checked((uint)(bytes / align)));
                stream.Flush(true);
                return true;
            }
            if (start + size > stream.Length) return false;
            if (tag == 0x20746D66 && size is >= 16 and <= 40) // fmt
            {
                ushort encoding = reader.ReadUInt16(), channels = reader.ReadUInt16();
                uint rate = reader.ReadUInt32(), byteRate = reader.ReadUInt32();
                ushort block = reader.ReadUInt16(), bits = reader.ReadUInt16();
                bool pcm = encoding == 1 && bits == 16 && channels is 1 or 2 && rate == 48000;
                bool iq = encoding == 3 && bits == 32 && channels == 2 && rate > 0;
                if ((!pcm && !iq) || block != channels * bits / 8 || byteRate != (ulong)rate * block) return false;
                align = block;
            }
            if (tag == 0x74636166 && size == 4) fact = start;
            stream.Position = start + size + (size & 1);
        }
        return false;
    }

    private static void WriteSize(Stream stream, long offset, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Position = offset;
        stream.Write(bytes);
    }

    internal static StationRecordingStatus ReadTask(string id)
    {
        var result = new StationRecordingStatus();
        if (!Directory.Exists(StationRecordingFiles.DirectoryPath)) return result;
        foreach (var path in Directory.EnumerateFiles(StationRecordingFiles.DirectoryPath, $"skyroof-*-{id}*.wav").Order(StringComparer.Ordinal))
        {
            if (!StationRecordingFiles.IsStationFile(path)) continue;
            try
            {
                using var reader = new WaveFileReader(path);
                result.Samples += reader.Length / reader.WaveFormat.BlockAlign;
                result.DurationSeconds += reader.TotalTime.TotalSeconds;
                result.Files.Add(Path.GetFileName(path));
            }
            catch (IOException) { /* Unavailable segment remains visible in the file inventory. */ }
        }
        return result;
    }
}
