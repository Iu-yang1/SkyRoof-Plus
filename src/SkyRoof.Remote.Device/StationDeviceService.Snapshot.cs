using Grpc.Core;
using SkyRoof.Remote.Ipc;
using System.Net.Sockets;

namespace SkyRoof.Remote.Device;

public sealed partial class StationDeviceService
{
    private async Task<DeviceSnapshot> ReadSnapshotAsync(string status, CancellationToken token)
    {
        _rxHz = await cat.ReadRxFrequencyAsync(token);
        long rxReadUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _txHz = await cat.ReadTxFrequencyAsync(token);
        var ptt = await cat.ReadPttAsync(token);
        // Mode may be changed on the physical panel, not just via Execute.
        _rxMode = await cat.ReadModeAsync(false, token);
        _txMode = await cat.ReadModeAsync(true, token);
        var result = new DeviceSnapshot
        {
            RxFrequencyHz = _rxHz,
            RxReadbackUtcMilliseconds = rxReadUtc,
            TxFrequencyHz = _txHz,
            RxMode = _rxMode,
            TxMode = _txMode,
            ActualPtt = ptt,
            ActiveTransactionId = _owner?.TransactionId ?? _cwActive?.TransactionId ?? "",
            ActiveSessionId = _owner?.SessionId ?? _cwActive?.SessionId ?? "",
            TransactionEpoch = _owner?.Epoch ?? _epoch,
            Revision = _revision,
            DigitalAutomationPaused = _digitalPaused,
            StatusText = status,
            DeviceProcessId = Environment.ProcessId,
            SupportsDuplexFrequencies = cat.SupportsDuplexFrequencies,
            NativeTxAvailable = cat is NativeIcomCatBackend native && native.Tx is not null
        };
        if (ctcssTone is int tone) result.ConfiguredCtcssTenthsHz = tone;
        result.CtcssApplyState = ctcssApplyState;
        if (cat is NativeIcomCatBackend nativeMode)
        {
            result.OperatingPath = nativeMode.OperatingPath;
            result.RadioModel = nativeMode.RadioModel;
            if (result.RadioModel != "IC-705" && result.OperatingPath != "SAT")
                result.DualwatchEnabled = await nativeMode.ReadDualWatchAsync(token);
        }
        if (cat is RadioCatBackend tcp && tcp.ReportsSplit) result.OperatingPath = tcp.OperatingPath;
        return result;
    }


}
