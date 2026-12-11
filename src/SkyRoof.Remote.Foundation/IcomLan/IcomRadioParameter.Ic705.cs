namespace SkyRoof.Remote.Foundation.IcomLan;

public sealed partial record IcomRadioParameter
{
    // IC-705 CI-V guide pp. 15, 27: fixed receiver byte 00, three edges
    // per BCD frequency range. Only documented commands are mapped.
    public static IcomRadioParameter ResolveIc705(string name, int range, int edge)
    {
        if (name == "FIXED_EDGE")
        {
            if (range is < 1 or > 17 || edge is < 1 or > 3)
                throw new ArgumentOutOfRangeException(nameof(range));
            byte bcd = (byte)((range / 10 << 4) | range % 10);
            return new(name, [0x27, 0x1E, bcd, (byte)edge], 10,
                $"U SCOPE_READ_EDGE {range} {edge}", $"U SCOPE_FIXED_EDGE {range} {edge}") { Ic705 = true };
        }
        if (name == "AF_GAIN") return new(name, [0x14, 0x01], 2, "", "") { Ic705 = true };
        if (name == "WLAN_MOD_LEVEL") return new(name, [0x1A, 0x05, 0x01, 0x17], 2, "", "") { Ic705 = true };
        if (name is "DATA_OFF_MOD" or "DATA_MOD")
            return new(name, [0x1A, 0x05, 0x01, name == "DATA_MOD" ? (byte)0x19 : (byte)0x18],
                1, "", "", ["MIC", "USB", "MIC/USB", "WLAN"]) { Ic705 = true };
        if (name is "MARKER") throw new NotSupportedException("IC-705 guide does not define scope marker command 27 20.");
        var parameter = Resolve(name, false, range, edge) with { Ic705 = true };
        return name switch
        {
            "SELECT" => parameter with { Choices = ["MAIN"] },
            "MODE" => parameter with { Choices = ["CENTER", "FIXED"] },
            _ => parameter
        };
    }
}
