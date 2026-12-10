namespace SkyRoof.Remote.Dsp;

internal static class Q65Command
{
    public static void SelfTest()
    {
        foreach (string mode in Q65Codec.Submodes)
        {
            var geometry = Q65Codec.Geometry(mode);
            Console.WriteLine($"Q65 {mode}: {geometry.Seconds}s, spacing={geometry.ToneSpacing}, slot={geometry.SlotSamples12k}, TX start={geometry.TxStartSamples12k}");
        }
        foreach (string mode in Q65Codec.Submodes)
            RoundTrip(mode, mode == "15A" ? "W1XYZ K1ABC R-40" : "CQ K1ABC FN42");
        RoundTrip("60B", "W1XYZ K1ABC -15");
        Q65SlotSelfTest.Run();
        Q65AdvancedSelfTest.Run();
    }

    private static void RoundTrip(string mode, string message)
    {
        var geometry = Q65Codec.Geometry(mode);
        var waveform = Q65Codec.Encode(geometry, message, 1500, 0.5f, 12000);
        var slot = new short[geometry.SlotSamples12k];
        waveform.CopyTo(slot, geometry.TxStartSamples12k);
        using var decoder = new Q65Decoder(geometry, new SkyRoof.Remote.Ipc.Q65RxConfiguration { RxHz = 1500, ToleranceHz = 100, ApMode = 0 });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var rows = decoder.Decode(slot, 100);
        clock.Stop();
        Console.WriteLine($"Q65 {mode} native decode: {clock.Elapsed.TotalMilliseconds:F2} ms; PCM bytes={slot.Length * sizeof(short)}");
        foreach (var row in rows) Console.WriteLine(row);
        if (!rows.Any(row => row.Text.Trim() == message && row.ApUsed == false))
            throw new InvalidDataException($"Q65 {mode} native roundtrip failed: {message}");
        Console.WriteLine($"PASS: Q65 {mode} native encode/decode and blind BP provenance, no RF.");
    }
}
