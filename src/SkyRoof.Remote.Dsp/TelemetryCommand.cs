using System.Security.Cryptography;
using System.Text.Json;
using NAudio.Wave;
using SkyRoof.Remote.Ipc;
using VE3NEA.SkyTlm.Core;

namespace SkyRoof.Remote.Dsp;

internal static class TelemetryCommand
{
    private sealed record Fixture(string File, int Norad, string Modulation, string Framing, double Baud, string Input, double Deviation, int Length);
    private sealed record Evidence(string File, int Norad, string Sha256, int Verified, Dictionary<string, int> PacketTypes, string? Error = null);

    private static readonly Fixture[] Existing =
    [
        new("ao73.wav", 39444, "BPSK", "AO40FEC", 1200, "tone-audio", 0, 256),
        new("ao27.wav", 22825, "AFSK", "AX25G3RUH", 1200, "fm-discriminator", 500, 0),
        new("aistechsat3.wav", 44103, "FSK", "AX100ASM", 4800, "fm-discriminator", 1200, 0),
        new("suomi_100.wav", 43804, "GMSK", "AX100ASM", 9600, "fm-discriminator", 2400, 0)
    ];

    public static void VerifyRecordedAudio(string directory)
    {
        foreach (var fixture in Existing) Verify(directory, fixture);
    }

    // Additional gr-satellites recorded RF cases; unsupported packet types are
    // reported independently, not folded into the established regression.
    public static void VerifyPublicAudio(string directory, string destination)
    {
        Fixture[] extra =
        [
            new("us01.wav", 42721, "FSK", "AX25G3RUH", 9600, "fm-discriminator", 0, 0),
            new("gomx_3.wav", 40949, "FSK", "AX100RS", 19200, "fm-discriminator", 0, 0),
            new("quetzal1.wav", 45598, "FSK", "AX25G3RUH", 4800, "fm-discriminator", 0, 0),
            new("facsat_1.wav", 43721, "FSK", "AX100ASM", 9600, "fm-discriminator", 0, 0)
        ];
        var reports = new List<Evidence>();
        foreach (var fixture in Existing.Concat(extra))
        {
            try { reports.Add(Verify(directory, fixture)); }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                reports.Add(new(fixture.File, fixture.Norad, "", 0, new(), error.Message));
                Console.WriteLine($"UNVERIFIED: {fixture.File}: {error.Message}");
            }
        }
        File.WriteAllText(destination, JsonSerializer.Serialize(reports, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        if (reports.Any(report => report.Verified == 0)) throw new InvalidDataException("Public audio corpus contains unverified recordings; inspect evidence report.");
    }

    private static Evidence Verify(string directory, Fixture fixture)
    {
        string path = Path.Combine(directory, fixture.File);
        using var audio = new AudioFileReader(path);
        if (audio.WaveFormat.SampleRate != 48000 || audio.WaveFormat.Channels != 1)
            throw new InvalidDataException("Expected original 48 kHz mono satellite recording.");
        int verified = 0;
        var packetTypes = new Dictionary<string, int>(StringComparer.Ordinal);
        var config = new TelemetryRxConfiguration { Enabled = true, NoradId = fixture.Norad,
            Modulation = fixture.Modulation, Framing = fixture.Framing, Baud = fixture.Baud, Input = fixture.Input,
            CenterHz = 1700, DeviationHz = fixture.Deviation, Differential = fixture.Modulation == "BPSK" };
        using var modem = new TelemetryModem(config, (frame, inner) =>
        {
            if (inner || frame.CrcValid != true || (fixture.Length != 0 && frame.Bytes.Length != fixture.Length)) return;
            verified++;
            var parsed = TelemetryFrameFields.Read(config, frame, inner);
            string key = $"{parsed.ParserId}/{parsed.PacketLayout}/{parsed.PacketType}/{parsed.Status}";
            packetTypes[key] = packetTypes.GetValueOrDefault(key) + 1;
        });
        var samples = new float[4096];
        int count;
        while ((count = audio.Read(samples, 0, samples.Length)) > 0) modem.Push(samples.AsSpan(0, count));
        modem.Flush();
        if (verified == 0) throw new InvalidDataException($"Remote telemetry {fixture.File}: no verified frame.");
        Console.WriteLine($"PASS: Remote telemetry original RF recording {fixture.File}: {verified} CRC/FEC verified frames.");
        using var input = File.OpenRead(path);
        return new(fixture.File, fixture.Norad, Convert.ToHexString(SHA256.HashData(input)), verified, packetTypes);
    }
}
