namespace SkyRoof.Remote.Foundation.IcomLan;

public sealed partial class IcomLanSatelliteCat
{
    private Task<T> OnBandAsync<T>(bool uplink,
        Func<CancellationToken, Task<T>> operation, CancellationToken ct) =>
        OnPathAsync(uplink, (_, token) => operation(token), ct);

    private async Task<T> OnPathAsync<T>(bool uplink,
        Func<bool, CancellationToken, Task<T>> operation, CancellationToken ct)
    {
        await _bandGate.WaitAsync(ct);
        try
        {
            byte[] mode = await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x16, 0x5A], 1), ct);
            if (mode[0] > 1) throw new InvalidDataException("Invalid satellite mode readback.");
            bool sat = mode[0] == 1;
            await _control.SelectBandAsync(sat && uplink, ct);
            try
            {
                byte split = sat ? (byte)0 : (await CivSocket.QueryAsync(new(RadioAddress, 0xE0, [0x0F], 1), ct))[0];
                duplex = sat || split == 1;
                if (uplink && !sat && split is not (0 or 1))
                    throw new InvalidOperationException("Repeater-offset TX is not an independent VFO; select simplex or split for direct TX tuning.");
                return await operation(!sat && uplink && split == 1, ct);
            }
            finally
            {
                if (sat && uplink && !CivSocket.QueryFailureTask.IsCompleted)
                    await _control.SelectBandAsync(false, ct);
            }
        }
        finally { _bandGate.Release(); }
    }
}
