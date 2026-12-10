using System.Globalization;
using VE3NEA;
namespace SkyRoof;

internal sealed partial class Q65ConsolePanel
{
    private void ShowLogQso()
    {
        string call = dxCall.Text.Trim().ToUpperInvariant();
        if (!Utils.CallsignRegex.IsMatch(call)) { txStatus.Text = T("InvalidCall"); return; }
        var hz = (long)Math.Round(rfMHz.Value * 1_000_000);
        string band = Q65LogBand.FromHz(hz);
        if (band.Length == 0) { txStatus.Text = T("UnknownBand"); return; }
        string Format(int? value) => value?.ToString("+00;-00;+00", CultureInfo.InvariantCulture) ?? "";
        LoqFt4QsoDialog.PopUp(ctx, new QsoInfo
        {
            StationCallsign = ctx.Settings.User.Call, MyGridSquare = ctx.Settings.User.Square,
            Call = call, Grid = dxGrid.Text.Trim().ToUpperInvariant(),
            Mode = "MFSK", Submode = "Q65", Q65Mode = mode.Text,
            Band = band, FrequencyHz = hz, PropagationMode = ctx.Settings.Q65Console.LogEme ? "EME" : "",
            Utc = qsoStarted ?? DateTime.UtcNow, EndUtc = DateTime.UtcNow,
            Sent = Format(sentReport), Recv = Format(string.Equals(call, reportPeer, StringComparison.OrdinalIgnoreCase) ? receivedReport : null)
        });
    }
}

internal static class Q65LogBand
{
    private static readonly (double Min, double Max, string Name)[] Bands =
    [
        (1.8,2,"160m"), (3.5,4,"80m"), (5.06,5.45,"60m"), (7,7.3,"40m"),
        (10.1,10.15,"30m"), (14,14.35,"20m"), (18.068,18.168,"17m"), (21,21.45,"15m"),
        (24.89,24.99,"12m"), (28,29.7,"10m"), (50,54,"6m"), (70,71,"4m"),
        (144,148,"2m"), (222,225,"1.25m"), (420,450,"70cm"), (902,928,"33cm"),
        (1240,1300,"23cm"), (2300,2450,"13cm"), (3300,3500,"9cm"), (5650,5925,"6cm"),
        (10000,10500,"3cm"), (24000,24250,"1.25cm"), (47000,47200,"6mm"), (75500,81000,"4mm")
    ];

    internal static string FromHz(long hz)
    {
        double mhz = hz / 1_000_000.0;
        foreach (var band in Bands) if (mhz >= band.Min && mhz <= band.Max) return band.Name;
        return "";
    }
}
