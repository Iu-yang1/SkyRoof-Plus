using SkyRoof.Remote.Foundation.IcomLan;

internal static class IcomLanRfScopeTests
{
    public static void Run()
    {
        var receiver = new IcomLanRfScopeReceiver(0xA2);
        byte[] frame = new byte[497];
        byte[] header = [0xFE, 0xFE, 0xE0, 0xA2, 0x27, 0, 0, 1, 1, 0,
            0, 0, 0x65, 0x35, 4, 0, 0, 5, 0, 0, 0];
        header.CopyTo(frame, 0);
        Array.Fill(frame, (byte)80, 21, 475);
        frame[^1] = 0xFD;
        receiver.Observe(frame);
        var sweep = receiver.Latest(false) ?? throw new InvalidOperationException("Missing MAIN scope.");
        if (sweep.LowerHz != 435_625_000 || sweep.UpperHz != 435_675_000 ||
            sweep.Samples.Any(x => x != 80))
            throw new InvalidOperationException("RF geometry or native bins incorrect.");
        if (!IcomLanRfScopeFrame.TryDecode(sweep.Encode(), out var decoded) ||
            decoded is null || decoded.UpperHz != sweep.UpperHz)
            throw new InvalidOperationException("RF SignalBus frame codec failed.");
        frame[6] = 1;
        frame[21] = 120;
        receiver.Observe(frame);
        if (receiver.Latest(true)?.Samples[0] != 120 || receiver.Latest(false)?.Samples[0] != 80)
            throw new InvalidOperationException("MAIN/SUB scope state was mixed.");
        var portable = new IcomLanRfScopeReceiver(0xA4, true);
        frame[3] = 0xA4;
        frame[6] = 0;
        portable.Observe(frame);
        if (portable.Latest(false)?.Samples[0] != 120)
            throw new InvalidOperationException("IC-705 native scope not decoded.");
        frame[6] = 1;
        portable.Observe(frame);
        if (portable.Latest(true) != null)
            throw new InvalidOperationException("IC-705 exposed a nonexistent SUB receiver.");
        var edge = IcomRadioParameter.ResolveIc705("FIXED_EDGE", 17, 3);
        if (edge.Query[2] != 0x17 || edge.Decode(edge.Encode("430000100 440000000")) != "430000100 440000000" ||
            edge.ParseSkyCatReadback("RANGE=17;EDGE=3;LOWER=430000100;UPPER=440000000") != "430000100 440000000")
            throw new InvalidOperationException("IC-705 BCD fixed-edge profile mismatch.");
        Console.WriteLine("PASS: native 27 00 RF decoder, IC-705 single receiver and BCD fixed-edge profile.");
    }
}
