namespace SkyRoof.Remote.Device;

internal sealed class NativeIcomCatBackend(NativeIcomCatSession session) : IStationRadioCat
{
    internal Task<string> ParameterAsync(string parameter, bool sub, string? value, int range, int edge, CancellationToken ct) =>
        session.Current.ParameterAsync(parameter, sub, value, range, edge, ct);
    internal NativeCwKeyer CreateCwKeyer() => new(session.Current);
    internal NativeIcomTxAudio? Tx => session.Tx;
    internal string OperatingPath => session.Current.OperatingPath;
    internal string RadioModel => session.Current.RadioModel;
    internal Task<bool> SetCtcssAsync(int tenthsHz, CancellationToken ct) => session.Current.SetCtcssAsync(tenthsHz, ct);
    internal Task<bool> ReadDualWatchAsync(CancellationToken ct) => session.Current.ReadDualWatchAsync(ct);
    internal Task<bool> SetDualWatchAsync(bool enabled, CancellationToken ct) => session.Current.SetDualWatchAsync(enabled, ct);
    internal Task PrepareLanModulationAsync(CancellationToken ct) =>
        session.Current.PrepareLanModulationAsync(ct);
    public bool SupportsDuplexFrequencies => session.Current.SupportsDuplexFrequencies;
    internal Task<bool> RefreshDuplexAsync(CancellationToken ct) => session.Current.RefreshDuplexAsync(ct);
    public Task<long> ReadRxFrequencyAsync(CancellationToken ct) =>
        session.Current.ReadFrequencyAsync(false, ct);
    public Task<long> ReadTxFrequencyAsync(CancellationToken ct) =>
        session.Current.ReadFrequencyAsync(true, ct);
    public Task<string> ReadModeAsync(bool uplink, CancellationToken ct) => session.Current.ReadModeAsync(uplink, ct);
    public Task<bool> ReadPttAsync(CancellationToken ct) =>
        session.Current.ReadPttAsync(ct);
    public Task SetRxFrequencyAsync(long hz, CancellationToken ct) =>
        session.Current.SetFrequencyAsync(false, hz, ct);
    public Task SetTxFrequencyAsync(long hz, CancellationToken ct) =>
        session.Current.SetFrequencyAsync(true, hz, ct);
    public Task SetRxModeAsync(string mode, CancellationToken ct) =>
        session.Current.SetModeAsync(false, mode, ct);
    public Task SetTxModeAsync(string mode, CancellationToken ct) =>
        session.Current.SetModeAsync(true, mode, ct);
    public Task SetPttAsync(bool on, CancellationToken ct) =>
        session.Current.SetPttAsync(on, ct);
}
