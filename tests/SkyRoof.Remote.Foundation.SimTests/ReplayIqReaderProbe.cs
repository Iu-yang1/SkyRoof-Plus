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
            VerifySigMf(path);
            VerifyRealIf(path);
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

    private static void VerifySigMf(string path)
    {
        File.WriteAllBytes(path, [0, 128, 255, 127, 0, 0, 0, 64]);
        const string metadata = """
            {"global":{"core:datatype":"ci16_le","core:sample_rate":48000,"core:version":"1.2.0"},
            "captures":[{"core:sample_start":0,"core:frequency":145935000,"core:datetime":"2026-10-04T12:00:00Z"}],"annotations":[]}
            """;
        using var reader = ReplayIqReader.Open(path, "sigmf", 0, metadataJson: metadata);
        Check(reader.SampleCount == 2 && reader.Format.SampleRate == 48000);
        Check(reader.Metadata.StartUtc == new DateTimeOffset(2026, 10, 4, 12, 0, 0, TimeSpan.Zero));
        Check(reader.Metadata.Captures?.Single().CenterHz == 145935000);
        var iq = new float[4];
        Check(reader.Read(iq) == 2 && iq[0] == -1 && iq[3] == .5f);
    }

    private static void VerifyRealIf(string path)
    {
        const int count = 4096, rate = 48000;
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write("RIFF"u8); writer.Write(36 + count * 4);
            writer.Write("WAVE"u8); writer.Write("fmt "u8); writer.Write(16);
            writer.Write((short)3); writer.Write((short)1);
            writer.Write(rate); writer.Write(rate * 4); writer.Write((short)4); writer.Write((short)32);
            writer.Write("data"u8); writer.Write(count * 4);
            for (int n = 0; n < count; n++)
                writer.Write((float)(.5 * Math.Cos(2 * Math.PI * (12000 + 1500) * n / rate)));
        }
        using var reader = ReplayIqReader.Open(path, "real-if", 0);
        Check(reader.Format.IsRealIf && reader.SampleCount == count);
        var iq = new float[count * 2];
        Check(reader.Read(iq) == count);
        for (int n = 64; n < count - 64; n++)
        {
            var (sin, cos) = Math.SinCos(2 * Math.PI * 1500 * n / rate);
            Check(Math.Abs(iq[2 * n] - .5 * cos) < .005 && Math.Abs(iq[2 * n + 1] - .5 * sin) < .005);
        }
        reader.Seek(131);
        var part = new float[514];
        Check(reader.Read(part) == 257 && part.SequenceEqual(iq.AsSpan(262, 514).ToArray()));
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidDataException("Replay IQ reader regression.");
    }
}
