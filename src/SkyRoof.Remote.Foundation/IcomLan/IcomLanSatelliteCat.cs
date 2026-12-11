namespace SkyRoof.Remote.Foundation.IcomLan;

/// <summary>IC-9700 SAT mode: MAIN downlink, SUB uplink. Never use 25/26 in SAT mode.</summary>
public sealed partial class IcomLanSatelliteCat(IcomLanCivSocket socket, byte radioAddress, string? splitRxVfo = null, IcomLanSatelliteCat.SplitSelectionRecovery? recovery = null, bool singleReceiver = false)
{
    private IcomLanCivSocket CivSocket => socket;
    private bool SingleReceiver => singleReceiver;
    public string RadioModel => SingleReceiver ? "IC-705" : "IC-9700";
    private byte RadioAddress => radioAddress;
    private readonly IcomLanCivControl _control = new(socket, radioAddress);
    private readonly IcomLanCivReadbacks _readbacks = new(socket, radioAddress);
    private readonly SplitSelectionRecovery _splitRecovery = recovery ?? new();
    private readonly SemaphoreSlim _bandGate = new(1, 1);

    // CI-V 16 5A and 0F distinguish SAT, split and simplex without changing VFO.
    private volatile bool duplex;
    private int repeaterDirection;
    private volatile string operatingPath = "UNKNOWN";
    public string OperatingPath => operatingPath;
    public bool SupportsDuplexFrequencies => duplex;

    public Task<bool> RefreshDuplexAsync(CancellationToken ct) =>
        OnPathAsync(false, (splitTx, token) => Task.FromResult(duplex), ct);

    public Task<long> ReadFrequencyAsync(bool uplink, CancellationToken ct) =>
        OnPathAsync(uplink, (splitTx, token) => ReadPathFrequencyAsync(uplink, splitTx, token), ct);

    public Task SetFrequencyAsync(bool uplink, long hz, CancellationToken ct) =>
        OnPathAsync(uplink, async (splitTx, token) =>
        {
            if (splitTx) await SetSplitFrequencyAsync(hz, token);
            else if (uplink && repeaterDirection != 0) await SetRepeaterTxFrequencyAsync(hz, token);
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
            var mod = new IcomLanModulationControl(socket, radioAddress, SingleReceiver);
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

}
