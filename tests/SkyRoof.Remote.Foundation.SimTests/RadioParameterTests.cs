using SkyRoof.Remote.Foundation.IcomLan;

internal static class RadioParameterTests
{
    internal static void Run()
    {
        var span = IcomRadioParameter.Resolve("SPAN", true, 0, 0);
        Check(span.Query.SequenceEqual(new byte[] { 0x27, 0x15, 1 }), "scope selector");
        Check(span.Encode("25000").SequenceEqual(new byte[] { 0, 0x50, 2, 0, 0 }), "scope span BCD");
        Check(span.ParseSkyCatReadback("SUB.SPAN=25000") == "25000", "scope readback");
        var reference = IcomRadioParameter.Resolve("REF", false, 0, 0);
        Check(reference.Encode("-5.5").SequenceEqual(new byte[] { 5, 0x50, 1 }), "reference BCD");
        Check(reference.Decode(reference.Encode("-5.5")) == "-5.5", "reference roundtrip");
        var gain = IcomRadioParameter.Resolve("RF_GAIN", false, 0, 0);
        Check(gain.Encode("255").SequenceEqual(new byte[] { 2, 0x55 }), "gain BCD");
        Check(gain.Decode(gain.Encode("127")) == "127", "gain roundtrip");
        var fixedEdge = IcomRadioParameter.Resolve("FIXED_EDGE", false, 2, 1);
        Check(fixedEdge.ParseSkyCatReadback("RANGE=2;EDGE=1;LOWER=430000000;UPPER=435000000") ==
            "430000000 435000000", "fixed edge roundtrip");
        Reject(() => span.Encode("12345"));
        Reject(() => reference.Encode("40"));
        Reject(() => fixedEdge.Encode("435000000 430000000"));
        Reject(() => gain.Encode("256"));
        Reject(() => IcomRadioParameter.Resolve("PTT", false, 0, 0));
        CheckCwPitch();
        Console.WriteLine("PASS: radio scope/gain/CW pitch typed parameter codec and validation.");
    }

    private static void CheckCwPitch()
    {
        var pitch = IcomRadioParameter.Resolve("CW_PITCH", false, 0, 0);
        Check(pitch.Query.SequenceEqual(new byte[] { 0x14, 0x09 }), "CW pitch CI-V selector");
        Check(pitch.Decode([0, 0]) == "300", "CW pitch minimum");
        Check(pitch.Decode([1, 0x28]) == "600", "CW pitch midpoint");
        Check(pitch.Decode([2, 0x55]) == "900", "CW pitch maximum");
        Check(pitch.ParseSkyCatReadback("FEFEE0A214090128FD") == "600", "CW pitch SkyCAT CI-V reply");
        Reject(() => pitch.Encode("600"));
        RejectData(() => pitch.Decode([2, 0x56]));
        RejectData(() => pitch.Decode([1, 0xAA]));
        RejectData(() => pitch.Decode([0]));
        RejectData(() => pitch.ParseSkyCatReadback("FEFEE0A214080128FD"));
        RejectData(() => pitch.ParseSkyCatReadback("RPRT -1"));
    }

    private static void RejectData(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidDataException or IOException) { return; }
        throw new InvalidDataException("Invalid CW pitch readback accepted.");
    }

    private static void Check(bool value, string label)
    {
        if (!value) throw new InvalidDataException(label);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new InvalidDataException("Invalid radio parameter accepted.");
    }
}
