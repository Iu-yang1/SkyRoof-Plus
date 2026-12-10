namespace SkyRoof.Remote.Foundation.IcomLan;

public sealed partial class IcomLanSatelliteCat
{
    private async Task<long> ReadPathFrequencyAsync(bool uplink, bool splitTx, CancellationToken token)
    {
        if (splitTx) return await ReadSplitFrequencyAsync(token);
        long selected = await _readbacks.ReadSelectedFrequencyAsync(token);
        if (!uplink || repeaterDirection == 0) return selected;
        return checked(selected + repeaterDirection * await ReadRepeaterOffsetAsync(token));
    }

    private async Task<long> ReadRepeaterOffsetAsync(CancellationToken token)
    {
        byte[] data = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x0C], 3), token);
        long value = 0, scale = 100;
        foreach (byte bcd in data)
        {
            if ((bcd & 15) > 9 || (bcd >> 4) > 9)
                throw new InvalidDataException("Invalid repeater offset BCD.");
            value += ((bcd & 15) + 10 * (bcd >> 4)) * scale;
            scale *= 100;
        }
        return value;
    }

    private async Task SetRepeaterTxFrequencyAsync(long hz, CancellationToken token)
    {
        long rx = await _readbacks.ReadSelectedFrequencyAsync(token);
        long offset = checked((hz - rx) * repeaterDirection);
        long limit = rx >= 1_000_000_000 ? 99_999_900 : 9_999_900;
        if (offset < 0 || offset > limit || offset % 100 != 0)
            throw new ArgumentException("Requested TX must preserve the selected DUP direction and use a 100 Hz offset step.");
        byte[] bcd = new byte[3];
        long value = offset / 100;
        foreach (ref byte digit in bcd.AsSpan())
        {
            digit = (byte)(((value / 10 % 10) << 4) | (value % 10));
            value /= 100;
        }
        await _control.WriteAsync([0x0D, .. bcd], token);
        if (await ReadRepeaterOffsetAsync(token) != offset)
            throw new IOException("Repeater offset readback mismatch.");
    }

    public Task<bool> ReadDualWatchAsync(CancellationToken token) =>
        SingleReceiver ? Task.FromResult(false) : OnBandAsync(false, async ct =>
        {
            byte[] reply = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x16, 0x59], 1), ct);
            if (reply[0] > 1) throw new InvalidDataException("Invalid Dualwatch readback.");
            return reply[0] == 1;
        }, token);

    public Task<bool> SetDualWatchAsync(bool enabled, CancellationToken token) =>
        SingleReceiver ? (enabled ? Task.FromException<bool>(new NotSupportedException("IC-705 has one receiver.")) : Task.FromResult(false)) : OnBandAsync(false, async ct =>
        {
            await _control.WriteAsync([0x16, 0x59, enabled ? (byte)1 : (byte)0], ct);
            byte[] reply = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x16, 0x59], 1), ct);
            if (reply[0] != (enabled ? 1 : 0)) throw new IOException("Dualwatch readback mismatch.");
            return enabled;
        }, token);
}
