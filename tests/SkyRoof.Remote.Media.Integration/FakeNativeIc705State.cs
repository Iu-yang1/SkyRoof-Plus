// Independent IC-705 wire model. Do not reuse the production register codec:
// tests must detect incorrect command selectors, not repeat their mistakes.
internal sealed class FakeNativeIc705State
{
    private byte[] frequency = [0, 0, 0x08, 0x32, 4];
    private byte[] mode = [1, 1];
    private byte[] dataMode = [0, 0];
    private readonly Dictionary<string, byte[]> registers = new()
    {
        ["1401"] = [1, 0x27],
        ["1A050117"] = [1, 0x28],
        ["1A050118"] = [0],
        ["1A050119"] = [0],
        ["271E1703"] = [0, 0, 0, 0x32, 4, 0, 0, 0, 0x33, 4]
    };
    private volatile bool ptt;
    public bool Ptt => ptt;
    private int onWrites, offWrites;
    public int PttOnWrites => Volatile.Read(ref onWrites);
    public int PttOffWrites => Volatile.Read(ref offWrites);

    public byte[] Apply(byte[] command) => command switch
    {
        [0x0F] => [0x0F, 0],
        [3] => [3, .. frequency],
        [5, _, _, _, _, _] => Store(ref frequency, command[1..]),
        [4] => [4, .. mode],
        [6, _, _] => Store(ref mode, command[1..]),
        [0x1A, 6] => [0x1A, 6, .. dataMode],
        [0x1A, 6, _, _] => Store(ref dataMode, command[2..]),
        [0x1C, 0] => [0x1C, 0, ptt ? (byte)1 : (byte)0],
        [0x1C, 0, 0] => SetPtt(false),
        [0x1C, 0, 1] => SetPtt(true),
        [0x14, 1, ..] => AccessRegister(command, 2),
        [0x1A, 5, 1, 0x17 or 0x18 or 0x19, ..] => AccessRegister(command, 4),
        [0x27, 0x1E, 0x17, 3, ..] => AccessRegister(command, 4),
        _ => throw new InvalidDataException("Unexpected IC-705 command: " + Convert.ToHexString(command))
    };

    private static byte[] Store(ref byte[] target, byte[] value)
    {
        target = value;
        return [0xFB];
    }

    private byte[] AccessRegister(byte[] command, int selectorLength)
    {
        string key = Convert.ToHexString(command.AsSpan(0, selectorLength));
        var previous = registers[key];
        if (command.Length == selectorLength) return [.. command, .. previous];
        if (command.Length != selectorLength + previous.Length)
            throw new InvalidDataException("Incorrect IC-705 register payload length.");
        registers[key] = command[selectorLength..];
        return [0xFB];
    }

    private byte[] SetPtt(bool on)
    {
        if (on)
        {
            string input = dataMode[0] == 1 ? "1A050119" : "1A050118";
            if (registers[input][0] != 3)
                throw new InvalidOperationException("IC-705 keyed before WLAN MOD confirmation.");
            Interlocked.Increment(ref onWrites);
        }
        else Interlocked.Increment(ref offWrites);
        ptt = on;
        return [0xFB];
    }
}
