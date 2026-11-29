namespace SkyRoof.Remote.Dsp;

internal static class NativeDigitalSelfTest
{
    internal static void Run()
    {
        foreach (var (mode, message) in new[] { ("FT8", "CQ K1ABC FN42"), ("WSPR", "K1ABC FN42 37"), ("MSK144", "K1ABC W9XYZ +00") })
        {
            var geometry = NativeDigitalCodec.Geometry(mode);
            var encoded = NativeDigitalCodec.Encode(geometry, message, 1500, 0.5f);
            var slot = new short[geometry.Seconds * 48000];
            encoded.CopyTo(slot, geometry.Start12k * 4);
            IEnumerable<Q65Decode> rows;
            if (mode == "MSK144")
            {
                using var rx = new NativeMskReceiver(1500, 100);
                var pings = new List<Q65Decode>();
                for (int i = 0; i < slot.Length; i += 14400)
                    pings.AddRange(rx.Push(slot.AsSpan(i, Math.Min(14400, slot.Length - i))));
                rows = pings;
            }
            else
            {
                using var decoder = new NativeDigitalSlotDecoder(geometry);
                rows = decoder.Decode(slot, 100);
            }
            foreach (var row in rows) Console.WriteLine(row);
            if (!rows.Any(row => row.Text.Trim() == message))
                throw new InvalidDataException("Native roundtrip failed: " + mode + " " + message);
            Console.WriteLine("PASS: native 48 kHz " + mode + " waveform and receive roundtrip.");
        }
        VerifyFt8Prefix();
    }

    private static void VerifyFt8Prefix()
    {
        const string message = "K1ABC W9XYZ -10";
        var geometry = NativeDigitalCodec.Geometry("FT8");
        var slot = new short[15 * 48000];
        NativeDigitalCodec.Encode(geometry, message, 1500, 0.5f).CopyTo(slot, geometry.Start12k * 4);
        using var decoder = new NativeDigitalSlotDecoder(geometry);
        var early = decoder.Decode(slot[..(141696 * 4)], 200, usePrefixApi: true);
        var final = decoder.Decode(slot, 200, usePrefixApi: true);
        if (!early.Any(x => x.Text.Trim() == message) || !final.Any(x => x.Text.Trim() == message))
            throw new InvalidDataException("FT8 checkpoint A/final decode missing known message.");
        Console.WriteLine("PASS: FT8 11.808 s checkpoint and final on same native handle.");
    }
}
