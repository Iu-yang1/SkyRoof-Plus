namespace SkyRoof.Remote.Foundation.IcomLan;

/// <summary>IC-9700 SAT mode: MAIN downlink, SUB uplink. Never use 25/26 in SAT mode.</summary>
public sealed partial class IcomLanSatelliteCat(IcomLanCivSocket socket, byte radioAddress)
{
    private IcomLanCivSocket CivSocket => socket;
    private byte RadioAddress => radioAddress;
    private readonly IcomLanCivControl _control = new(socket, radioAddress);
    private readonly IcomLanCivReadbacks _readbacks = new(socket, radioAddress);
    private readonly SemaphoreSlim _bandGate = new(1, 1);

    // CI-V 16 5A and 0F distinguish SAT, split and simplex without changing VFO.
    private volatile bool duplex;
    public bool SupportsDuplexFrequencies => duplex;

    public Task<bool> RefreshDuplexAsync(CancellationToken ct) =>
        OnPathAsync(false, (splitTx, token) => Task.FromResult(duplex), ct);

    public Task<long> ReadFrequencyAsync(bool uplink, CancellationToken ct) =>
        OnPathAsync(uplink, (splitTx, token) => splitTx
            ? ReadSplitFrequencyAsync(token) : _readbacks.ReadSelectedFrequencyAsync(token), ct);

    public Task SetFrequencyAsync(bool uplink, long hz, CancellationToken ct) =>
        OnPathAsync(uplink, async (splitTx, token) =>
        {
            if (splitTx) await SetSplitFrequencyAsync(hz, token);
            else await _control.SetSelectedFrequencyAsync(hz, token);
            return true;
        }, ct);

    public Task<string> ReadModeAsync(bool uplink, CancellationToken ct) =>
        OnPathAsync(uplink, async (splitTx, token) =>
        {
            var (mode, data) = await ReadPathModeAsync(splitTx, token);
            return mode.ToModeName(data);
        }, ct);

    public Task SetModeAsync(bool uplink, string mode, CancellationToken ct) =>
        OnPathAsync(uplink, async (splitTx, token) =>
        {
            var request = IcomCivModeRequest.Parse(mode);
            var (previous, _) = await ReadPathModeAsync(splitTx, token);
            byte filter = previous.Filter is >= 1 and <= 3 ? previous.Filter : (byte)1;
            if (splitTx)
            {
                await SetSplitModeAsync(request, filter, token);
                return true;
            }
            await _control.SetSelectedModeAsync(new(request.Code, filter), token);
            if (request.Code is 0 or 1 or 2 or 5)
                await _control.SetDataModeAsync(request.Data, filter, token);
            return true;
        }, ct);

    public Task PrepareLanModulationAsync(CancellationToken ct) =>
        OnPathAsync(true, async (splitTx, token) =>
        {
            var (_, data) = await ReadPathModeAsync(splitTx, token);
            var mod = new IcomLanModulationControl(socket, radioAddress);
            if (await mod.ReadAsync(data, token) != IcomLanModulationInput.Lan)
                await mod.SetAsync(data, IcomLanModulationInput.Lan, token);
            return true;
        }, ct);

    public Task<bool> ReadPttAsync(CancellationToken ct) => _readbacks.ReadPttAsync(ct);

    public Task SetPttAsync(bool on, CancellationToken ct) => on
        ? OnBandAsync(false, async token =>
        {
            await _control.SetPttAsync(true, token);
            return true;
        }, ct)
        : _control.SetPttAsync(false, ct);

    private Task<T> OnBandAsync<T>(bool uplink,
        Func<CancellationToken, Task<T>> operation, CancellationToken ct) =>
        OnPathAsync(uplink, (_, token) => operation(token), ct);

    private async Task<T> OnPathAsync<T>(bool uplink,
        Func<bool, CancellationToken, Task<T>> operation, CancellationToken ct)
    {
        await _bandGate.WaitAsync(ct);
        try
        {
            byte[] mode = await socket.QueryAsync(new(radioAddress, 0xE0, [0x16, 0x5A], 1), ct);
            if (mode[0] > 1) throw new InvalidDataException("Invalid satellite mode readback.");
            bool sat = mode[0] == 1;
            await _control.SelectBandAsync(sat && uplink, ct);
            try
            {
                byte split = sat ? (byte)0 : (await socket.QueryAsync(new(radioAddress, 0xE0, [0x0F], 1), ct))[0];
                duplex = sat || split == 1;
                if (uplink && !sat && split is not (0 or 1))
                    throw new InvalidOperationException("Repeater-offset TX is not an independent VFO; select simplex or split for direct TX tuning.");
                return await operation(!sat && uplink && split == 1, ct);
            }
            finally
            {
                if (sat && uplink && !socket.QueryFailureTask.IsCompleted)
                    await _control.SelectBandAsync(false, ct);
            }
        }
        finally { _bandGate.Release(); }
    }
}
