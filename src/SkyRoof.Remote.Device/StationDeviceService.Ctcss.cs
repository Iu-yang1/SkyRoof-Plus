using System.Globalization;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

public sealed partial class StationDeviceService
{
    private int? ctcssTone = ReadCtcssPolicy();
    private string ctcssApplyState = "not-applied";

    private static int? ReadCtcssPolicy()
    {
        var value = Environment.GetEnvironmentVariable("SKYROOF_TX_CTCSS_TENTHS");
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int tone) || !CtcssTonePolicy.Valid(tone))
            throw new ArgumentException("SKYROOF_TX_CTCSS_TENTHS must be a supported tone or 0.");
        return tone;
    }

    private async Task<(string Description, bool Changed)> SetCtcssPolicyAsync(DeviceCommand command, CancellationToken ct)
    {
        if (!command.HasCtcssTenthsHz || !CtcssTonePolicy.Valid(command.CtcssTenthsHz))
            throw new ArgumentException("Choose a supported CTCSS tone (0 = off).");
        int tone = command.CtcssTenthsHz;
        if (await cat.ReadPttAsync(ct) || !CtcssTonePolicy.Fm(await cat.ReadModeAsync(true, ct)))
            ctcssApplyState = "deferred-until-fm-tx";
        else
            await ApplyCtcssAsync(tone, ct);
        ctcssTone = tone;
        return ("ctcss-policy-updated", true);
    }

    private async Task ReassertCtcssAsync(string mode, CancellationToken ct)
    {
        if (ctcssTone is int tone && CtcssTonePolicy.Fm(mode))
            await ApplyCtcssAsync(tone, ct);
    }

    private async Task ApplyCtcssAsync(int tone, CancellationToken ct)
    {
        ctcssApplyState = "unconfirmed";
        bool confirmed = cat switch
        {
            NativeIcomCatBackend native => await native.SetCtcssAsync(tone, ct),
            RadioCatBackend tcp => await tcp.SetCtcssAsync(tone, ct),
            _ => throw new InvalidOperationException("This CAT backend does not implement TX tone.")
        };
        ctcssApplyState = confirmed ? "last-readback-confirmed" : "last-command-acknowledged";
    }
}
