using System.Diagnostics;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Dsp;

internal static class Q65ReferenceComparison
{
    private sealed record Row(string Text, float FrequencyHz, float DtSeconds, float SnrDb);
    private sealed record Measurement(string Mode, string PcmSha256, Row[] Rows,
        double MedianDecodeMs, double CpuMs, long ManagedAllocatedBytes, long WorkingSetBytes);

    internal static void Run(string output)
    {
        var measurements = new List<Measurement>();
        foreach (string mode in new[] { "15A", "30A", "60B", "120D", "300A" })
            measurements.Add(Measure(mode));
        File.WriteAllText(output, JsonSerializer.Serialize(measurements, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static Measurement Measure(string mode)
    {
        var geometry = Q65Codec.Geometry(mode);
        const string message = "CQ K1ABC FN42";
        var pcm = new short[geometry.SlotSamples12k];
        Q65Codec.Encode(geometry, message, 1000, .25f, 12000).CopyTo(pcm, geometry.TxStartSamples12k);
        var noise = new Random(610);
        for (int n = 0, length = pcm.Length; n < length; n++)
            pcm[n] = (short)Math.Clamp(pcm[n] + noise.Next(-128, 129), short.MinValue, short.MaxValue);
        string digest = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(pcm.AsSpan())));
        using var decoder = new Q65Decoder(geometry, new Q65RxConfiguration { RxHz = 1000, ToleranceHz = 100, ApMode = 0 });
        _ = decoder.Decode(pcm, 100);
        var timings = new List<double>();
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        long allocated = GC.GetTotalAllocatedBytes(true);
        Q65Decode[] rows = [];
        for (int run = 0; run < 3; run++)
        {
            var watch = Stopwatch.StartNew();
            rows = decoder.Decode(pcm, 101 + run);
            timings.Add(watch.Elapsed.TotalMilliseconds);
        }
        if (!rows.Any(row => row.Text.Trim() == message))
            throw new InvalidDataException("Q65 reference decode failed: " + mode);
        var numeric = rows.Select(row => new Row(row.Text, row.FrequencyHz, row.DtSeconds, row.SnrDb))
            .OrderBy(row => row.Text, StringComparer.Ordinal).ThenBy(row => row.FrequencyHz).ToArray();
        process.Refresh();
        return new(mode, digest, numeric, timings.Order().ElementAt(1),
            (process.TotalProcessorTime - cpu).TotalMilliseconds, GC.GetTotalAllocatedBytes(true) - allocated, process.WorkingSet64);
    }
}
