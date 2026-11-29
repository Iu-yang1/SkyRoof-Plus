namespace SkyRoof.Remote.Foundation.IcomLan;

// IC-9700 CI-V reference guide, commands 25/26: MAIN selected/unselected VFO.
// Never use these commands in SAT mode or switch the selected VFO to tune split TX.
public sealed partial class IcomLanSatelliteCat
{
    private async Task<long> ReadSplitFrequencyAsync(CancellationToken ct)
    {
        byte[] data = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x25, 1], 5), ct);
        if (!global::SkyRoof.IcomCivFrequencyCodec.TryDecode(data, out long hz))
            throw new InvalidDataException("Invalid split VFO frequency.");
        return hz;
    }

    private async Task SetSplitFrequencyAsync(long hz, CancellationToken ct)
    {
        if (hz <= 0 || !global::SkyRoof.IcomCivFrequencyCodec.TryEncode(hz, 5, out var bcd))
            throw new ArgumentOutOfRangeException(nameof(hz));
        await _control.WriteAsync([0x25, 1, .. bcd], ct);
        if (await ReadSplitFrequencyAsync(ct) != hz)
            throw new IOException("Split VFO frequency readback mismatch.");
    }

    private async Task<(IcomCivMode Mode, bool Data)> ReadPathModeAsync(bool splitTx, CancellationToken ct)
    {
        if (splitTx)
        {
            byte[] data = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x26, 1], 3), ct);
            if (data[1] > 1 || data[2] > 3)
                throw new InvalidDataException("Invalid split VFO mode readback.");
            return (new IcomCivMode(data[0], data[2]), data[1] == 1);
        }
        var mode = await _readbacks.ReadSelectedModeAsync(ct);
        bool enabled = mode.Code is 0 or 1 or 2 or 5 &&
            (await _readbacks.ReadDataModeAsync(ct)).Enabled;
        return (mode, enabled);
    }

    private async Task SetSplitModeAsync(IcomCivModeRequest mode, byte filter, CancellationToken ct)
    {
        await _control.WriteAsync([0x26, 1, mode.Code, mode.Data ? (byte)1 : (byte)0,
            mode.Data ? filter : (byte)0], ct);
        var (actual, data) = await ReadPathModeAsync(true, ct);
        if (actual.Code != mode.Code || data != mode.Data || (mode.Data && actual.Filter != filter))
            throw new IOException("Split VFO mode readback mismatch.");
    }
}
