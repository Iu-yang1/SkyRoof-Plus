using SkyRoof.Remote.Foundation.IcomLan;
using System.Globalization;

namespace SkyRoof.Remote.Device;

public enum CatDialect { SkyCat, Rigctld, IcomLanSatellite, RigctldSplit }

public sealed partial class RadioCatBackend(RigctldLink link, CatDialect dialect) : IStationRadioCat
{
    internal async Task<string> ParameterAsync(IcomRadioParameter parameter, bool sub, string? value, CancellationToken ct)
    {
        if (dialect != CatDialect.SkyCat)
            return await HamlibParameterAsync(parameter, sub, value, ct);
        if (parameter.Key == "RF_GAIN" && sub)
            throw new InvalidOperationException("SkyCAT RF_GAIN targets the selected receiver; explicit SUB gain requires native LAN.");
        if (value is not null)
            await link.WriteAsync(parameter.SkyCatWritePrefix + " " + value, ct);
        string actual = parameter.ParseSkyCatReadback(await link.ReadStringAsync(parameter.SkyCatRead, ct));
        if (value is not null && actual != value)
            throw new IOException("SkyCAT parameter readback differs from request.");
        return actual;
    }

    internal async Task<bool> SetCtcssAsync(int tenthsHz, CancellationToken ct)
    {
        if (tenthsHz > 0) await link.WriteAsync("C " + tenthsHz.ToString(CultureInfo.InvariantCulture), ct);
        var command = tenthsHz == 0 ? "U TONE 0" : "U TONE 1";
        if (dialect == CatDialect.SkyCat)
        {
            // Pinned SkyCAT exposes setters but no tone readback.
            await link.WriteAsync(command, ct);
            return false;
        }
        string reply = await link.ReadStringAsync(command, ct);
        if (reply is "RPRT -4" or "RPRT -11")
        {
            if (tenthsHz == 0) await link.WriteAsync("C 0", ct);
            if (await link.ReadLongAsync("c", ct) != tenthsHz)
                throw new IOException("Hamlib CTCSS readback mismatch.");
            return true;
        }
        if (reply != "RPRT 0") throw new IOException("Hamlib tone enable command rejected: " + reply);
        if (await link.ReadLongAsync("u TONE", ct) != (tenthsHz == 0 ? 0 : 1) ||
            (tenthsHz > 0 && await link.ReadLongAsync("c", ct) != tenthsHz))
            throw new IOException("Hamlib CTCSS readback mismatch.");
        return true;
    }

    internal bool SupportsCwKeyer => dialect == CatDialect.SkyCat;
    public bool SupportsDuplexFrequencies => dialect == CatDialect.SkyCat || splitEnabled;
    public Task<long> ReadRxFrequencyAsync(CancellationToken ct) => link.ReadLongAsync("f", ct);
    public async Task<long> ReadTxFrequencyAsync(CancellationToken ct) =>
        await link.ReadLongAsync(await UseSplitAsync(ct) ? "i" : "f", ct);
    public async Task<bool> ReadPttAsync(CancellationToken ct)
    {
        var readback = await link.ReadLongAsync("t", ct);
        return readback switch
        {
            0 => false,
            1 => true,
            _ => throw new IOException("Invalid CAT PTT readback: " + readback)
        };
    }
    public Task SetRxFrequencyAsync(long hz, CancellationToken ct) =>
        link.WriteAsync("F " + hz.ToString(CultureInfo.InvariantCulture), ct);
    public async Task SetTxFrequencyAsync(long hz, CancellationToken ct) =>
        await link.WriteAsync((await UseSplitForWriteAsync(ct) ? "I " : "F ") +
            hz.ToString(CultureInfo.InvariantCulture), ct);
    public async Task<string> ReadModeAsync(bool uplink, CancellationToken ct)
    {
        var value = await link.ReadModeAsync(uplink && await UseSplitAsync(ct) ? "x" : "m", ct);
        return value.ToUpperInvariant() switch
        {
            "PKTUSB" => "USB-D", "PKTLSB" => "LSB-D", "PKTFM" => "FM-D",
            "PKTAM" => "AM-D", var mode => mode
        };
    }

    private static string ModeToken(string mode) => mode.ToUpperInvariant() switch
    {
        "USB-D" => "PKTUSB", "LSB-D" => "PKTLSB", "FM-D" => "PKTFM",
        "AM-D" => "PKTAM", var value => value
    };

    public Task SetRxModeAsync(string mode, CancellationToken ct) =>
        link.WriteAsync("M " + ModeToken(mode) + " 0", ct);
    public async Task SetTxModeAsync(string mode, CancellationToken ct) =>
        await link.WriteAsync((await UseSplitForWriteAsync(ct) ? "X " : "M ") + ModeToken(mode) + " 0", ct);
    public Task SetPttAsync(bool on, CancellationToken ct) =>
        link.WriteAsync(on ? "T 1" : "T 0", ct);
}
