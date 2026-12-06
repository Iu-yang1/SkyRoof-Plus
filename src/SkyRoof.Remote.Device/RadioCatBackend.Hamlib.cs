using System.Globalization;
using SkyRoof.Remote.Foundation.IcomLan;

namespace SkyRoof.Remote.Device;

public sealed partial class RadioCatBackend
{
    private volatile bool splitEnabled;
    internal bool ReportsSplit => dialect == CatDialect.RigctldSplit;
    internal string OperatingPath => splitEnabled ? "SPLIT" : "SIMPLEX";

    internal Task<bool> RefreshDuplexAsync(CancellationToken ct) => UseSplitAsync(ct);

    private async Task<bool> UseSplitAsync(CancellationToken ct)
    {
        if (dialect == CatDialect.SkyCat) return true;
        if (dialect != CatDialect.RigctldSplit) return false;
        splitEnabled = false;
        var lines = (await link.ReadSplitAsync(ct)).Split('\n');
        if (lines.Length != 2 || lines[0] is not ("0" or "1") ||
            string.IsNullOrWhiteSpace(lines[1]))
            throw new IOException("Hamlib split/VFO readback unavailable.");
        splitEnabled = lines[0] == "1";
        return splitEnabled;
    }

    private async Task<bool> UseSplitForWriteAsync(CancellationToken ct)
    {
        bool wasSplit = splitEnabled;
        bool current = await UseSplitAsync(ct);
        if (wasSplit && !current)
            throw new IOException("Split was disabled before TX write; no RX VFO write issued.");
        return current;
    }

    // Hamlib RF is a normalized receiver gain, not the Icom raw register.
    // Other Icom-specific scope fields must not be forwarded to an unrelated radio.
    private async Task<string> HamlibParameterAsync(IcomRadioParameter parameter, bool sub,
        string? value, CancellationToken ct)
    {
        if (parameter.Key == "CW_PITCH" && !sub && value is null)
        {
            string pitch=await link.ReadStringAsync("l CWPITCH",ct);
            if(!int.TryParse(pitch,NumberStyles.Integer,CultureInfo.InvariantCulture,out int hz)||hz<=0)
                throw new IOException("Invalid Hamlib CW pitch readback.");
            return hz.ToString(CultureInfo.InvariantCulture);
        }
        if (parameter.Key != "RF_GAIN" || sub)
            throw new InvalidOperationException("This Hamlib backend exposes selected receiver RF gain only.");
        if (value is not null)
        {
            int raw = int.Parse(value, CultureInfo.InvariantCulture);
            await link.WriteAsync("L RF " + (raw / 255.0).ToString("F6", CultureInfo.InvariantCulture), ct);
        }
        string reply = await link.ReadStringAsync("l RF", ct);
        if (!double.TryParse(reply, NumberStyles.Float, CultureInfo.InvariantCulture, out double gain) ||
            !double.IsFinite(gain) || gain is < 0 or > 1)
            throw new IOException("Invalid Hamlib RF gain readback.");
        // Hamlib drivers quantize gain differently; report actual readback.
        return ((int)Math.Round(gain * 255, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
    }
}
