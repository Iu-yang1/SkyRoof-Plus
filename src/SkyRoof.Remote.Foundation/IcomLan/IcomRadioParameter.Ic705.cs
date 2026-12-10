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
