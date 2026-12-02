using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

public sealed partial class StationDeviceService
{
    private async Task RefreshDuplexAsync(CancellationToken token)
    {
        if (cat is NativeIcomCatBackend native) await native.RefreshDuplexAsync(token);
        else if (cat is RadioCatBackend tcp) await tcp.RefreshDuplexAsync(token);
    }

    private async Task<(string Description, bool Changed)> SetDualWatchAsync(DeviceCommand command, CancellationToken token)
    {
        if (cat is not NativeIcomCatBackend native)
            throw new InvalidOperationException("Dualwatch requires native IC-9700 CAT.");
        await native.SetDualWatchAsync(command.DualwatchEnabled, token);
        return ("dualwatch-applied", true);
    }

    private async Task InterruptTimedForManualEditAsync(DeviceOperation operation, CancellationToken token)
    {
        if (operation is not (DeviceOperation.DeviceRxFrequency or DeviceOperation.DeviceTxFrequency or
            DeviceOperation.DeviceRxMode or DeviceOperation.DeviceTxMode or DeviceOperation.DeviceSetDualwatch)) return;
        if (_owner is not { } active || active.TransactionId != _timedTransaction) return;
        if (cat is RadioCatBackend) await RefreshDuplexAsync(token);
        if (operation is DeviceOperation.DeviceRxFrequency or DeviceOperation.DeviceRxMode && cat.SupportsDuplexFrequencies)
            return;
        var end = new DeviceCommand { TransactionId = active.TransactionId, SessionId = active.SessionId };
        if ((await EndAsync(end, true, token)).Changed) ++_revision;
        _digitalPaused = true;
    }
}
