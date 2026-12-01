namespace SkyRoof.Remote.Foundation.IcomLan;

public sealed partial class IcomLanSatelliteCat
{
    public Task<bool> SetCtcssAsync(int tenthsHz, CancellationToken ct) =>
        OnPathAsync(true, async (splitTx, token) =>
        {
            if (splitTx) throw new InvalidOperationException("Native CI-V split TX tone addressing is not implemented; use SAT, simplex, DUP or SkyCAT.");
            if (tenthsHz > 0)
            {
                var encoded = EncodeCtcss(tenthsHz);
                await _control.WriteAsync([0x1B, 0x00, .. encoded], token);
                var actual = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x1B, 0x00], 3), token);
                if (!actual.AsSpan().SequenceEqual(encoded)) throw new IOException("CTCSS tone readback mismatch.");
            }
            byte expected = tenthsHz == 0 ? (byte)0 : (byte)1;
            await _control.WriteAsync([0x16, 0x42, expected], token);
            byte[] reply = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x16, 0x42], 1), token);
            if (reply[0] != expected) throw new IOException("CTCSS enable readback mismatch.");
            return true;
        }, ct);

    internal static byte[] EncodeCtcss(int tenthsHz)
    {
        if (tenthsHz is < 1 or > 999999) throw new ArgumentOutOfRangeException(nameof(tenthsHz));
        var data = new byte[3];
        for (int i = data.Length - 1; i >= 0; i--)
        {
            data[i] = (byte)((tenthsHz / 10 % 10 << 4) | tenthsHz % 10);
            tenthsHz /= 100;
        }
        return data;
    }
}
