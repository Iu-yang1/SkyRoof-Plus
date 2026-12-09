using System.Buffers.Binary;
using System.Text.Json;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;
using SkyRoof.Telemetry;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.Remote.Dsp;

internal static class TelemetryReplaySelfTest
{
    internal static async Task RunAsync(string corpus)
    {
        string root = Path.Combine(Path.GetTempPath(), "skyroof-replay-" + Guid.NewGuid().ToString("N"));
        try
        {
            VerifyAricaArchive(root);
            await VerifyRecording(root, Path.Combine(corpus, "pass_t211s_type01.iq"), -5289, 1, 192304);
            await VerifyRecording(root, Path.Combine(corpus, "pass_t032s_type14.iq"), -3087, 14, 192124);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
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
                    Check(item.GetProperty("fields").GetArrayLength() > 0);
                }
            }
            Check(found, $"Missing known UNNE-1B Type {type} clock {clock}.");
            if (reference is null) reference = verified.ToArray();
            else Check(reference.SequenceEqual(verified), "Different valid frames at different block sizes.");
        }
        Console.WriteLine($"PASS: replay recorded Type {type}, CRC, fields, archive, block invariance.");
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

    private static void Check(bool value, string message = "Replay regression.")
    {
        if (!value) throw new InvalidDataException(message);
    }
}
