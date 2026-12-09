using System.Buffers.Binary;
using System.Text.Json;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;
using SkyRoof.Telemetry;
using VE3NEA.SkyTlm.Core;
using VE3NEA.SkyTlm.Deframing;

namespace SkyRoof.Remote.Dsp;

internal static class TelemetryReplaySelfTest
{
    internal static async Task RunAsync(string corpus)
    {
        string root = Path.Combine(Path.GetTempPath(), "skyroof-replay-" + Guid.NewGuid().ToString("N"));
        try
        {
            VerifyAricaArchive(root);
            VerifySoftCombination();
            VerifyLongFrames();
            VerifySharedFields();
            VerifySupplementalIndex();
            VerifyNativeWireRanges();
            await VerifyRawFrameArchiveAsync(root);
            await VerifyExportAsync(root);
            await VerifySpectrumConsumerAsync();
            await VerifyRecording(root, Path.Combine(corpus, "pass_t211s_type01.iq"), -5289, 1, 192304);
            await VerifyRecording(root, Path.Combine(corpus, "pass_t032s_type14.iq"), -3087, 14, 192124);
            await VerifyAutomaticRecording(root, Path.Combine(corpus, "pass_t032s_type14.iq"));
            await VerifyVoice(root, Path.Combine(corpus, "pass_t122s_voice.iq"));
            await VerifySegmentedRecording(root, Path.Combine(corpus, "pass_t211s_type01.iq"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static async Task VerifySpectrumConsumerAsync()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var frames = new List<ReplaySpectrumRow>();
        var tap = new ReplaySpectrumTap(48000, row =>
        {
            entered.Set();
            release.Wait();
            frames.Add(row);
        });
        try
        {
            var iq = new float[4096 * 2];
            tap.Push(iq, 0);
            Check(entered.Wait(TimeSpan.FromSeconds(5)), "Spectrum consumer did not start.");
            // While the consumer is deliberately blocked, the producer must return.
            await Task.Delay(70); // Pass the FFT publication deadline, so the second row must be queued.
            await Task.Run(() => tap.Push(iq, 4096)).WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            release.Set();
            await tap.DisposeAsync();
        }
        Check(frames.Count == 2 && frames.All(f => f.Dbfs.Length == 1024) &&
            frames[1].EndSample == 8192, "Spectrum queue failed to drain both actual rows.");
    }

    private static async Task VerifyRecording(string root, string path, double offset, int type, uint clock)
    {
        var profile = new TelemetryRxConfiguration
        {
            Enabled = true, NoradId = 101101, Satellite = "UNNE-1B",
            DecoderProtocol = "unne1b", Modulation = "FSK", Framing = "HADES",
            Baud = 200, DeviationHz = 820, Input = "iq-cf32"
        };
        var identity = new ReplayIdentity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), profile.NoradId, null);
        string[]? reference = null;
        foreach (int size in new[] { 4096, 257 })
        {
            using var reader = ReplayIqReader.OpenRaw(path, new(50000, ReplayIqEncoding.Cf32));
            using var control = new ReplayRunControl();
            var attempt = identity with { AttemptId = Guid.NewGuid() };
            string folder = await new TelemetryReplaySession(profile, attempt).RunArchivedAsync(reader,
                new(OffsetHz: offset, BlockSamples: size), control, root);
            Check(control.State == ReplayRunState.Completed && File.Exists(Path.Combine(folder, "completed.json")));
            var verified = new List<string>();
            bool found = false;
            foreach (string line in File.ReadLines(Path.Combine(folder, "frames.jsonl")))
            {
                using var doc = JsonDocument.Parse(line);
                var item = doc.RootElement;
                Check(item.GetProperty("sourceKind").GetString() == "OfflineReplay");
                Check(item.GetProperty("capturedUtc").ValueKind == JsonValueKind.Null);
                if (item.GetProperty("crcValid").ValueKind != JsonValueKind.True) continue;
                string hex = item.GetProperty("hex").GetString()!;
                verified.Add(hex);
                byte[] bytes = Convert.FromHexString(hex);
                if (bytes.Length >= 5 && bytes[0] >> 4 == type &&
                    BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(1)) == clock)
                {
                    found = true;
                    var fields = item.GetProperty("fields");
                    Check(fields.GetArrayLength() > 0);
                    Check(fields.EnumerateArray().Where(field => field.GetProperty("name").GetString() != "Satellite")
                        .All(field => field.GetProperty("bitSpans").GetArrayLength() > 0), "Recorded native fields must have wire ranges.");
                }
            }
            Check(found, $"Missing known UNNE-1B Type {type} clock {clock}.");
            if (reference is null) reference = verified.ToArray();
            else Check(reference.SequenceEqual(verified), "Different valid frames at different block sizes.");
        }
        Console.WriteLine($"PASS: replay recorded Type {type}, CRC, fields, archive, block invariance.");
    }

    private static async Task VerifyAutomaticRecording(string root, string path)
    {
        var profile = new TelemetryRxConfiguration
        {
            Enabled = true, NoradId = 101101, Satellite = "UNNE-1B", DecoderProtocol = "unne1b",
            Modulation = "FSK", Framing = "HADES", Baud = 200, DeviationHz = 820, Input = "iq-cf32"
        };
        using var reader = ReplayIqReader.OpenRaw(path, new(50000, ReplayIqEncoding.Cf32));
        using var control = new ReplayRunControl();
        var identity = new ReplayIdentity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), profile.NoradId, null);
        var acquisition = new List<string>();
        string folder = await new TelemetryReplaySession(profile, identity)
            .RunArchivedAsync(reader, new(AutoTune: true), control, root, new(AcquisitionDetail: acquisition.Add));
        Check(acquisition.Any(s => s.StartsWith("Spectral acquisition", StringComparison.Ordinal)), "Acquisition progress missing.");
        Check(File.Exists(Path.Combine(folder, "spectrum.jsonl")), "Automatic replay did not produce live spectrum.");
        bool found = false;
        foreach (string line in File.ReadLines(Path.Combine(folder, "frames.jsonl")))
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.GetProperty("crcValid").ValueKind != JsonValueKind.True) continue;
            string? hex = doc.RootElement.GetProperty("hex").GetString();
            if (hex is null) continue;
            byte[] bytes = Convert.FromHexString(hex);
            if (bytes.Length >= 5 && bytes[0] >> 4 == 14 &&
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(1)) == 192124) found = true;
        }
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "attempt.json")));
        var report = manifest.RootElement.GetProperty("options").GetProperty("autoTuneReport");
        Console.WriteLine("Automatic real IQ acquisition: " + report.ToString());
        Check(found, "One-click automatic tuning failed to decode the known real UNNE-1B Type 14 frame.");
    }

    private static async Task VerifySegmentedRecording(string root, string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int cut = (bytes.Length / 16) * 8;
        string a = Path.Combine(root, "part1.iq"), b = Path.Combine(root, "part2.iq");
        File.WriteAllBytes(a, bytes.AsSpan(0, cut).ToArray());
        File.WriteAllBytes(b, bytes.AsSpan(cut).ToArray());
        var profile = new TelemetryRxConfiguration
        {
            Enabled = true, NoradId = 101101, Satellite = "UNNE-1B", DecoderProtocol = "unne1b",
            Modulation = "FSK", Framing = "HADES", Baud = 200, DeviationHz = 820, Input = "iq-cf32"
        };
        var identity = new ReplayIdentity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), profile.NoradId, null);
        var format = new ReplayIqFormat(50000, ReplayIqEncoding.Cf32);
        async Task<string[]> Decode(IReplayIqSource reader)
        {
            using (reader)
            using (var control = new ReplayRunControl())
            {
                string directory = await new TelemetryReplaySession(profile, identity with { AttemptId = Guid.NewGuid() })
                    .RunArchivedAsync(reader, new(OffsetHz: -5289, BlockSamples: 257), control, root);
                return File.ReadLines(Path.Combine(directory, "frames.jsonl")).Select(line =>
                {
                    using var doc = JsonDocument.Parse(line);
                    return doc.RootElement.GetProperty("crcValid").ValueKind == JsonValueKind.True
                        ? doc.RootElement.GetProperty("hex").GetString() : null;
                }).OfType<string>().ToArray();
            }
        }
        var single = await Decode(ReplayIqReader.OpenRaw(path, format));
        var segmented = await Decode(new ReplaySegmentedSource(
            [ReplayIqReader.OpenRaw(a, format), ReplayIqReader.OpenRaw(b, format)], new(null, null, [])));
        Check(single.Length > 0 && single.SequenceEqual(segmented), "Contiguous segment boundary changed real CRC-valid frames.");
        Console.WriteLine("PASS: real UNNE-1B CRC-valid frames invariant across physical file split.");
    }

    private static async Task VerifyVoice(string root, string path)
    {
        var profile = new TelemetryRxConfiguration
        {
            Enabled = true, NoradId = 101101, Satellite = "UNNE-1B",
            DecoderProtocol = "unne1b", Modulation = "FSK", Framing = "HADES",
            Baud = 200, DeviationHz = 820, Input = "iq-cf32", DecodeMedia = true
        };
        var identity = new ReplayIdentity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), profile.NoradId, null);
        using var reader = ReplayIqReader.OpenRaw(path, new(50000, ReplayIqEncoding.Cf32));
        using var control = new ReplayRunControl();
        string folder = await new TelemetryReplaySession(profile, identity).RunArchivedAsync(reader,
            new(OffsetHz: -8437), control, root);
        var numbers = new HashSet<int>();
        foreach (string line in File.ReadLines(Path.Combine(folder, "frames.jsonl")))
        {
            using var doc = JsonDocument.Parse(line);
            byte[] bytes = Convert.FromHexString(doc.RootElement.GetProperty("hex").GetString()!);
            if (bytes.Length == 37 && bytes[0] == 0xFC)
            {
                Check(doc.RootElement.GetProperty("crcValid").ValueKind == JsonValueKind.Null);
                numbers.Add(bytes[1]);
            }
        }
        Check(Enumerable.Range(0, 6).All(numbers.Contains), "Missing real UNNE voice subframes.");
        bool wav = false;
        foreach (string line in File.ReadLines(Path.Combine(folder, "products.jsonl")))
        {
            using var doc = JsonDocument.Parse(line);
            var product = doc.RootElement;
            string file = product.GetProperty("file").GetString()!;
            if (!file.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) continue;
            byte[] data = File.ReadAllBytes(Path.Combine(folder, file));
            if (product.GetProperty("received").GetInt32() >= 6 && data.Length >= 44 + 6 * 3200 * 2 &&
                data.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
                BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24, 4)) == 8000)
                wav = true;
        }
        Check(wav, "No archived 8 kHz CODEC2 voice for six real subframes.");
        Console.WriteLine("PASS: real UNNE type 15, no-CRC identity and CODEC2 WAV.");
    }

    private static void VerifySupplementalIndex()
    {
        var identity = new ReplayIdentity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 101101, null);
        ReplayFrame At(double time, byte value) => new(identity,
            new Frame { Bytes = [value], Framing = Framing.HADES, CrcValid = true },
            false, (long)(time * 48000), DateTimeOffset.UtcNow, time);
        var index = new ReplaySupplementalIndex([At(1, 1), At(1.4, 1), At(4, 1), At(4.1, 1), At(1, 2)]);
        index.Observe(At(1.15, 1), 1.15);
        var accepted = new List<ReplayFrame>();
        index.Drain(accepted.Add);
        Check(accepted.Select(frame => (frame.RecordingSeconds, frame.Frame.Bytes[0]))
            .SequenceEqual(new (double?, byte)[] { (1, 2), (4, 1) }),
            "Supplemental deduplication lost independent RF times or retained duplicate candidates.");
    }

    private static void VerifySharedFields()
    {
        var config = new TelemetryRxConfiguration { NoradId = 61781, Framing = "CCSDS" };
        var transfer = new Frame { Bytes = [0x01, 0x24, 3, 4, 5], Framing = Framing.CCSDS, CrcValid = true };
        Check(TelemetryFrameFields.Describe(config, transfer, false).Any(f => f.Name == "Virtual channel" && f.Value == "2"),
            "ASRTU-1 outer transfer header missing.");
        Check(!TelemetryFrameFields.Describe(config, transfer with { CrcValid = false }, false).Any(),
            "Failed CRC must not be shown as verified engineering fields.");
    }

    private static void VerifyNativeWireRanges()
    {
        foreach (var (type, length) in new[] { (1,29),(2,15),(3,27),(4,5),(5,25),(6,133),(8,29),(9,121),(10,15),(12,62),(14,36),(15,2) })
        {
            byte[] bytes = Enumerable.Range(0, length).Select(index => (byte)(index * 17 + 31)).ToArray();
            bytes[0] = (byte)((type << 4) | 12);
            var profile = new TelemetryRxConfiguration { NoradId = 101101, DecoderProtocol = "unne1b", Framing = "HADES" };
            var parsed = TelemetryFrameFields.Read(profile, new Frame { Bytes = bytes, Framing = Framing.HADES, CrcValid = true }, false);
            AssertMapped(parsed, bytes, ["Satellite"]);
            if (type == 1)
            {
                var battery = parsed.Fields.Single(field => field.Name == "VBAT1");
                Check(battery.BitSpans.SequenceEqual(new TelemetryBitSpan[] { new(92,4), new(112,8) }) &&
                    battery.BitOffset is null, "Packed UNNE battery field must retain two disjoint ranges.");
            }
        }
        var fc = new byte[256]; fc[0] = 0x80;
        AssertMapped(TelemetryFrameFields.Read(new() { NoradId = 39444, Framing = "AO40FEC" },
            new Frame { Bytes = fc, Framing = Framing.AO40FEC, CrcValid = true }, false), fc, []);
        var tm = new byte[] { 0x01, 0x24, 3, 4, 5 };
        var asrtu = new TelemetryRxConfiguration { NoradId = 61781, Framing = "CCSDS" };
        AssertMapped(TelemetryFrameFields.Read(asrtu, new Frame { Bytes = tm, Framing = Framing.CCSDS, CrcValid = true }, false), tm, ["Protocol"]);
        var packet = new byte[] { 0x08, 0x02, 0xC0, 0x01, 0, 0, 0 };
        AssertMapped(TelemetryFrameFields.Read(asrtu, new Frame { Bytes = packet, Framing = Framing.CCSDS, CrcValid = null }, true), packet, ["Protocol"]);
        var image = new byte[100]; image[0] = 1; image[2] = 32;
        AssertMapped(TelemetryFrameFields.Read(new() { NoradId = 68796, Framing = "AX25G3RUH" },
            new Frame { Bytes = image, Framing = Framing.AX25G3RUH, CrcValid = true }, false), image, []);
        var geo = new byte[69]; geo[0] = 1; geo[2] = 60; geo[3] = 1; geo[4] = 9;
        geo[8] = 0xff; geo[9] = 0xd8; geo[10] = 0xff; geo[11] = 0xd9;
        AssertMapped(TelemetryFrameFields.Read(new() { NoradId = 999999, Framing = "GEOSCAN" },
            new Frame { Bytes = geo, Framing = Framing.GEOSCAN, CrcValid = true }, false), geo, []);
        geo[0] = 3;
        BinaryPrimitives.WriteUInt32LittleEndian(geo.AsSpan(5), 0x6f6b6f31);
        AssertMapped(TelemetryFrameFields.Read(new() { NoradId = 999999, Framing = "GEOSCAN" },
            new Frame { Bytes = geo, Framing = Framing.GEOSCAN, CrcValid = true }, false), geo, ["Data length"]);
        Console.WriteLine("PASS: native emitted field wire-range coverage (synthetic geometry fixtures, not RF validation).");
    }

    private static void AssertMapped(TelemetryPayloadResult parsed, byte[] bytes, string[] constants)
    {
        var native = parsed.Fields.Where(field => field.FieldId == field.Source + ":" + field.Name).ToArray();
        Check(native.Length > 0, "Native parser produced no fields.");
        foreach (var field in native)
        {
            if (constants.Contains(field.Name)) continue;
            Check(field.BitSpans.Length > 0 && field.BitSpans.All(span =>
                span.BitOffset >= 0 && span.BitLength > 0 && span.BitOffset + span.BitLength <= bytes.Length * 8),
                "Missing or invalid bit span for " + field.Name);
        }
    }

    private static void VerifyLongFrames()
    {
        foreach (var (type, length) in new[] { (6, 135), (9, 123), (12, 64) })
        {
            var wire = new byte[length];
            wire[0] = (byte)((type << 4) | 12);
            for (int i = 1; i < length - 2; i++) wire[i] = (byte)(17 * i + 31);
            ushort crc = Crc16CcittFalse.Compute(wire.AsSpan(0, length - 2));
            BinaryPrimitives.WriteUInt16BigEndian(wire.AsSpan(length - 2), crc);
            var frame = Unne1bDeframer.TryParsePacket(wire);
            Check(frame?.CrcValid == true && frame.Bytes.Length == length - 2, "Long telemetry CRC or length regression.");
            var profile = new TelemetryRxConfiguration { NoradId = 101101, Modulation = "FSK", Framing = "HADES", Baud = 200 };
            Check(TelemetryFrameFields.Describe(profile, frame!, false).Any(), "Long telemetry field parsing missing.");
            wire[length / 2] ^= 1;
            Check(Unne1bDeframer.TryParsePacket(wire) is null, "Corrupted long frame accepted.");
        }
    }

    private static void VerifySoftCombination()
    {
        byte[] wire = new byte[31];
        wire[0] = 0x1C;
        for (int i = 1; i < 29; i++) wire[i] = (byte)(i * 17);
        ushort crc = Crc16CcittFalse.Compute(wire.AsSpan(0, 29));
        wire[29] = (byte)(crc >> 8); wire[30] = (byte)crc;
        float[] ToSoft(byte[] bytes) => bytes.SelectMany(v => Enumerable.Range(0, 8)
            .Select(i => ((v >> (7 - i)) & 1) != 0 ? 1f : -1f)).ToArray();
        var a = (byte[])wire.Clone(); var b = (byte[])wire.Clone();
        a[3] ^= 0x80; b[4] ^= 0x80;
        var sa = ToSoft(a); var sb = ToSoft(b);
        sa[24] *= .1f; sb[32] *= .1f;
        // Use the actual SkyTlm hard-decision sign convention.
        if (SoftBits.Hard(1f) == 0)
        {
            for (int i = 0; i < sa.Length; i++) { sa[i] = -sa[i]; sb[i] = -sb[i]; }
        }
        var frame = Unne1bDeframer.Combine(new(0, sa, a), new(0, sb, b));
        Check(frame?.CrcValid == true && frame.Bytes.SequenceEqual(Unne1bDeframer.TryParsePacket(wire)!.Bytes));
        Check(Unne1bDeframer.Combine(new(0, sa, a), new(0, sa, a)) is null);
        Console.WriteLine("PASS: two CRC-invalid aligned soft hypotheses recover one CRC-valid UNNE frame.");
    }

    private static void VerifyAricaArchive(string root)
    {
        var profile = new TelemetryRxConfiguration { NoradId = 68796, Satellite = "ARICA-2" };
        var id = new ReplayIdentity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 68796, null);
        using var archive = new TelemetryReplayArchive(root, id, profile, new(), 48000);
        void Accept(byte[] bytes, bool crc) => archive.AcceptFrame(new(id,
            new Frame { Bytes = bytes, CrcValid = crc, Framing = Framing.AX25G3RUH, TimeSeconds = 1 },
            false, 48000, DateTimeOffset.UtcNow, 1));
        byte[] packet = new byte[100];
        packet[0] = 0x76; packet[2] = 0x20;
        Accept(packet, true);
        packet[3] = 1;
        Accept(packet, true);
        packet[2] = 0x40;
        Accept(packet, false);
        Accept(Convert.FromHexString("94A662B2A68A6094A662B2A688E103F0736176656420274141412720617420626F783A2031"), true);
        archive.Complete();
        using var log = File.OpenText(Path.Combine(archive.DirectoryPath, "arica2-evidence.log"));
        var restored = Arica2CaptureSession.ReadKissLog(log);
        var progress = restored.Progress(0x76);
        Check(progress is { Received: 1, Conflicts: 1 }, "CRC-invalid ARICA evidence or missing conflict.");
        using var message = JsonDocument.Parse(File.ReadLines(Path.Combine(archive.DirectoryPath, "frames.jsonl")).Last());
        Check(message.RootElement.GetProperty("aricaMessage").GetProperty("message").GetString() == "AAA");
        Console.WriteLine("PASS: historical ARICA-2 evidence, CRC gate, conflicts and message archive.");
    }

    private static async Task VerifyRawFrameArchiveAsync(string root)
    {
        const int norad = 999999;
        var profile = new TelemetryRxConfiguration { NoradId = norad, Satellite = "Unregistered fixture" };
        var id = new ReplayIdentity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), norad, null);
        using var archive = new TelemetryReplayArchive(root, id, profile, new(), 48000);
        byte[] bytes = [0x01, 0x02, 0xA5, 0xFF];
        foreach (bool? crc in new bool?[] { true, false, null })
        {
            var frame = new Frame { Bytes = bytes, CrcValid = crc, Framing = Framing.AO40FEC };
            archive.AcceptFrame(new(id, frame, false, 48000, DateTimeOffset.UtcNow, 1));
        }
        string rawPath = Path.Combine(archive.DirectoryPath, "raw-frames.jsonl");
        using (var stream = new FileStream(rawPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream))
        {
            int rawCount = 0;
            while (reader.ReadLine() is not null) rawCount++;
            Check(rawCount == 3, "Raw frames must be readable before finalization.");
        }
        archive.Complete();
        var raw = File.ReadAllLines(rawPath);
        var results = File.ReadAllLines(Path.Combine(archive.DirectoryPath, "frames.jsonl"));
        Check(raw.Length == 3 && results.Length == 3, "Original/derived frame count mismatch.");
        for (int i = 0; i < raw.Length; i++)
        {
            using var evidence = JsonDocument.Parse(raw[i]);
            using var interpreted = JsonDocument.Parse(results[i]);
            var e = evidence.RootElement;
            var p = interpreted.RootElement;
            Check(e.GetProperty("frameIndex").GetInt64() == i && p.GetProperty("frameIndex").GetInt64() == i);
            Check(e.GetProperty("hex").GetString() == "0102A5FF" && p.GetProperty("hex").GetString() == "0102A5FF");
            Check(!e.TryGetProperty("fields", out _) && p.GetProperty("fields").GetArrayLength() == 0);
            Check(e.GetProperty("crcValid").ValueKind == p.GetProperty("crcValid").ValueKind);
            Check(p.GetProperty("payloadStatus").GetString() == (i == 1 ? "crc-failed" : "unparsed"));
        }
        string definitionPath = Path.Combine(archive.DirectoryPath, "fixture-definition.json");
        await File.WriteAllTextAsync(definitionPath, """
            {"id":"fixture-voltage","norad":[999999],"endian":"le","default":"housekeeping",
             "layouts":{"housekeeping":{"fields":[{"name":"Voltage","type":"uint","bits":16,"scale":0.01,"units":"V"}]}}}
            """);
        string derived = Path.Combine(archive.DirectoryPath, "reparsed.jsonl");
        long count = await TelemetryFrameReparse.RunAsync(archive.DirectoryPath, derived, definitionPath, CancellationToken.None);
        Check(count == 3 && File.ReadAllLines(rawPath).SequenceEqual(raw), "Reparse changed original raw evidence.");
        using var parsed = JsonDocument.Parse(File.ReadLines(derived).First());
        var p0 = parsed.RootElement;
        Check(p0.GetProperty("parserId").GetString() == "fixture-voltage" &&
            p0.GetProperty("packetLayout").GetString() == "housekeeping");
        var voltage = p0.GetProperty("fields")[0];
        Check(voltage.GetProperty("unit").GetString() == "V" &&
            Math.Abs(voltage.GetProperty("numericValue").GetDouble() - 5.13) < .00001 &&
            voltage.GetProperty("rawValue").GetString() == "513" &&
            voltage.GetProperty("bitOffset").GetInt32() == 0 && voltage.GetProperty("bitLength").GetInt32() == 16);
        var truncated = VE3NEA.SkyTlm.Telemetry.TelemetryDefinition.Parse("""
            {"id":"short-fixture","norad":[999999],"default":"data",
             "layouts":{"data":{"fields":[{"name":"Header","bits":8},{"name":"Voltage","bits":64}]}}}
            """);
        var shortResult = TelemetryFrameFields.Read(profile, new Frame { Bytes = bytes, CrcValid = true, Framing = Framing.AO40FEC }, false, truncated);
        Check(shortResult.Status == "partial" && shortResult.Fields.Length == 1 &&
            shortResult.Fields[0].RawValue == "1" && shortResult.Fields[0].BitOffset == 0,
            "Partial packet must preserve only fields actually available on wire.");
        var invalid = VE3NEA.SkyTlm.Telemetry.TelemetryDefinition.Parse("""
            {"id":"invalid-fixture","norad":[999999],"default":"bad",
             "layouts":{"bad":{"fields":[{"name":"Bad","type":"unsupported","bits":8}]}}}
            """);
        var failure = TelemetryFrameFields.Read(profile, new Frame { Bytes = bytes, CrcValid = true, Framing = Framing.AO40FEC }, false, invalid);
        Check(failure.Status == "parser-error" && failure.Fields.Length == 0, "Unsupported field must not abort raw archive processing.");
        var routed = profile.Clone();
        routed.Framing = "AO40FEC";
        routed.Transmitter = "channel-A";
        routed.DownlinkHz = 437000000;
        routed.PayloadProtocolVersion = "2";
        routed.PayloadDefinitionJson = """
            {"id":"route-fixture","norad":[999999],"default":"data",
             "skyroofRoute":{"framing":"AO40FEC","transmitter":"channel-A","downlinkHz":437000000,"version":"2"},
             "layouts":{"data":{"fields":[{"name":"Header","bits":4},{"name":"Signed","type":"int","bits":4}]}}}
            """;
        var valid = new Frame { Bytes = new byte[] { 0x1F }, CrcValid = true, Framing = Framing.AO40FEC };
        var routeResult = TelemetryFrameFields.Read(routed, valid, false);
        Check(routeResult.Status == "fields-available" && routeResult.ProtocolVersion == "2" &&
            routeResult.Fields.Any(field => field.Name == "Signed" && field.RawValue == "-1" && field.BitOffset == 4 && field.BitLength == 4));
        routed.Transmitter = "channel-B";
        Check(TelemetryFrameFields.Read(routed, valid, false).Status == "route-mismatch");
        Console.WriteLine("PASS: historical reparse, definition provenance, engineering units and parser error isolation.");
        Console.WriteLine("PASS: unknown telemetry, nullable CRC and independent raw frame archive.");
    }

    private static async Task VerifyExportAsync(string root)
    {
        string source = Path.Combine(root, "export-fixture.jsonl");
        await File.WriteAllLinesAsync(source, [
            """{"framing":"AX25G3RUH","crcValid":true,"hex":"C0DB01","capturedUtc":"2026-01-01T00:00:00.123456Z"}""",
            """{"framing":"AX25G3RUH","crcValid":false,"hex":"FF","capturedUtc":"2026-01-01T00:00:00Z"}""",
            """{"framing":"AO40FEC","crcValid":true,"hex":"01"}"""
        ]);
        string kiss = Path.Combine(root, "export-fixture.kiss");
        var count = await ReplayFrameExport.RunAsync(source, kiss, "kiss", CancellationToken.None);
        Check(count.Written == 1 && count.Skipped == 2);
        Check(File.ReadAllBytes(kiss).SequenceEqual(new byte[] { 0xC0, 0, 0xDB, 0xDC, 0xDB, 0xDD, 1, 0xC0 }));
        string pcap = Path.Combine(root, "export-fixture.pcap");
        count = await ReplayFrameExport.RunAsync(source, pcap, "pcap", CancellationToken.None);
        byte[] capture = File.ReadAllBytes(pcap);
        Check(count.Written == 1 && count.Skipped == 2 && capture.Length == 43);
        Check(BinaryPrimitives.ReadUInt32LittleEndian(capture) == 0xa1b2c3d4u &&
            BinaryPrimitives.ReadUInt32LittleEndian(capture.AsSpan(20)) == 3 &&
            BinaryPrimitives.ReadUInt32LittleEndian(capture.AsSpan(28)) == 123456);
        Check(capture.AsSpan(40).SequenceEqual(new byte[] { 0xC0, 0xDB, 1 }));
        Console.WriteLine("PASS: verified AX.25 KISS escaping and PCAP timestamps, non-AX.25 and failed CRC skipped.");
    }

    private static void Check(bool value, string message = "Replay regression.")
    {
        if (!value) throw new InvalidDataException(message);
    }
}
