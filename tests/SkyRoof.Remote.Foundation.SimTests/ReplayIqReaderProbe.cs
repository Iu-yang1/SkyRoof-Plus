using SkyRoof.Remote.Foundation.Signals;

internal static class ReplayIqReaderProbe
{
    internal static void Run()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [0, 128, 255, 127, 0, 0, 0, 64]);
            using (var raw = ReplayIqReader.OpenRaw(path, new(48000, ReplayIqEncoding.Cs16)))
            {
                var samples = new float[2];
                Check(raw.SampleCount == 2 && raw.Read(samples) == 1);
                Check(samples[0] == -1 && samples[1] == 32767f / 32768f);
                Check(raw.Read(samples) == 1 && samples[0] == 0 && samples[1] == 0.5f);
                Check(raw.Read(samples) == 0);
                raw.Seek(0);
                Check(raw.Read(samples) == 1 && samples[0] == -1);
            }
            using (var raw = ReplayIqReader.OpenRaw(path, new(48000, ReplayIqEncoding.Cs16, SwapIq: true)))
            {
                var samples = new float[2];
                Check(raw.Read(samples) == 1 && samples[1] == -1);
            }
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write("RIFF"u8); writer.Write(52);
                writer.Write("WAVE"u8);
                writer.Write("JUNK"u8); writer.Write(1); writer.Write((byte)1); writer.Write((byte)0);
                writer.Write("fmt "u8); writer.Write(16);
                writer.Write((short)1); writer.Write((short)2);
                writer.Write(48000); writer.Write(192000); writer.Write((short)4); writer.Write((short)16);
                writer.Write("data"u8); writer.Write(4);
                writer.Write((short)-32768); writer.Write((short)16384);
                // RIFF size excludes its initial eight bytes.
                writer.BaseStream.Position = 4;
                writer.Write((int)writer.BaseStream.Length - 8);
            }
            File.WriteAllText(path + ".json", """
                {"StartUtc":"2026-10-04T12:00:00Z","Events":[{"Utc":"2026-10-04T12:00:00Z","EventType":"satellite","NoradId":101101,"Satellite":"UNNE-1B","TransmitterId":"telemetry"}]}
                """);
            using (var wave = ReplayIqReader.OpenWave(path))
            {
                var samples = new float[8];
                Check(wave.Format.SampleRate == 48000 && wave.SampleCount == 1);
                Check(wave.Metadata.StartUtc == new DateTimeOffset(2026, 10, 4, 12, 0, 0, TimeSpan.Zero));
                Check(wave.Metadata.Events.Single().NoradId == 101101);
                Check(wave.Read(samples) == 1 && samples[0] == -1 && samples[1] == 0.5f);
                Check(wave.Read(samples) == 0);
            }
            VerifyRf64(path);
            File.WriteAllText(path + ".json", """{"StartUtc":"2026-10-04T12:00:00","Events":[]}""");
            Check(ReplayRecordingMetadata.Read(path).StartUtc is null);
            File.WriteAllText(path + ".json", "{");
            Check(ReplayRecordingMetadata.Read(path).Warning is not null);
            File.WriteAllBytes(path, [1, 2, 3]);
            try
            {
                using var invalid = ReplayIqReader.OpenRaw(path, new(48000, ReplayIqEncoding.Cf32));
                throw new InvalidOperationException("Accepted a partial complex sample.");
            }
            catch (InvalidDataException) { }
        }
        finally { File.Delete(path); File.Delete(path + ".json"); }
    }

    private static void VerifyRf64(string path)
    {
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write("RF64"u8); writer.Write(uint.MaxValue); writer.Write("WAVE"u8);
            writer.Write("ds64"u8); writer.Write(28u);
            writer.Write(0UL); writer.Write(16UL); writer.Write(2UL); writer.Write(0u);
            writer.Write("fmt "u8); writer.Write(16u);
            writer.Write((short)3); writer.Write((short)2);
            writer.Write(48000); writer.Write(384000); writer.Write((short)8); writer.Write((short)32);
            writer.Write("data"u8); writer.Write(uint.MaxValue);
            writer.Write(0.25f); writer.Write(-0.5f); writer.Write(-0.75f); writer.Write(1.0f);
            long end = writer.BaseStream.Length;
            writer.BaseStream.Position = 20;
            writer.Write((ulong)(end - 8));
        }
        using var reader = ReplayIqReader.OpenWave(path);
        Check(reader.SampleCount == 2 && reader.Format.Encoding == ReplayIqEncoding.Cf32);
        reader.Seek(1);
        float[] samples = new float[2];
        Check(reader.Read(samples) == 1 && samples[0] == -0.75f && samples[1] == 1f);
        Check(reader.Read(samples) == 0);
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidDataException("Replay IQ reader regression.");
    }
}
