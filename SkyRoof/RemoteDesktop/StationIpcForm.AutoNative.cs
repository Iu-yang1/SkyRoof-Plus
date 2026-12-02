using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private readonly TextBox beaconMessage = new() { Width = 200 };
    private readonly NumericUpDown beaconInterval = new() { Minimum = 1, Maximum = 1000000, Value = 2, Width = 80 };

    private Control CreateBeaconRow() => Row("WSPR message", beaconMessage, "Interval (120 s slots)", beaconInterval,
        "Attempts = beacon transmissions; MSK144 uses DIGITAL period.");

    private void ApplyNativeAutoFields(AutoQsoStart request)
    {
        request.NativePeriodSeconds = request.Mode == "MSK144" ? (int)(mskPeriod.SelectedItem ?? 15) : request.Mode == "WSPR" ? 120 : 15;
        request.NativeToleranceHz = (float)nativeTolerance.Value;
        request.BeaconMessage = beaconMessage.Text.Trim();
        request.BeaconIntervalSlots = (int)beaconInterval.Value;
    }

    private void AddNativeAutoFields(string mode, Dictionary<string, object?> body)
    {
        var request = new AutoQsoStart { Mode = mode };
        ApplyNativeAutoFields(request);
        body["mode"] = mode;
        body["nativePeriodSeconds"] = request.NativePeriodSeconds;
        body["nativeToleranceHz"] = request.NativeToleranceHz;
        body["beaconMessage"] = request.BeaconMessage;
        body["beaconIntervalSlots"] = request.BeaconIntervalSlots;
    }
}
