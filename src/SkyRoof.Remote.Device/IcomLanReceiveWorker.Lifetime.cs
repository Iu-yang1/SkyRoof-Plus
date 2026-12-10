using SkyRoof.Remote.Foundation.IcomLan;
using SkyRoof.Remote.Foundation.Media;

namespace SkyRoof.Remote.Device;

internal sealed partial class IcomLanReceiveWorker
{
    private readonly IcomLanSatelliteCat.SplitSelectionRecovery _splitSelectionRecovery = new();

    private async Task RunAttachedSessionAsync(IcomLanCivSocket civ, IcomLanAudioSocket audio,
        IcomLanControlConnection control, IcomLanAudioCodec codec, CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bool native = string.Equals(Environment.GetEnvironmentVariable("SKYROOF_CAT_DIALECT"),
            "icom-lan-satellite", StringComparison.OrdinalIgnoreCase);
        try
        {
            if (native)
            {
                var radio = control.Capabilities ?? throw new IOException("Missing radio capabilities.");
                bool ic705 = string.Equals(radio.RadioName, "IC-705", StringComparison.OrdinalIgnoreCase);
                if (!ic705 && !string.Equals(radio.RadioName, "IC-9700", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Native CAT requires an authenticated IC-9700 or IC-705 profile.");
                var tx = control.NegotiatedTxRate == 0 ? null : new NativeIcomTxAudio(audio,
                    checked((int)control.NegotiatedTxRate), (IcomLanAudioCodec)control.NegotiatedTxCodec);
                var cat = new IcomLanSatelliteCat(civ, radio.CivAddress,
                    Environment.GetEnvironmentVariable("SKYROOF_ICOM_SPLIT_RX_VFO"), _splitSelectionRecovery, ic705);
                await cat.RecoverSplitSelectionAsync(ct);
                catSession.Attach(cat, tx);
                await device.RecoverAfterRestartAsync(ct);
            }
            if (string.Equals(Environment.GetEnvironmentVariable("SKYROOF_ICOM_LAN_RF_SCOPE"),
                "true", StringComparison.OrdinalIgnoreCase))
                await civ.EnableRfScopeAsync(control.Capabilities, ct);
            await SuperviseMediaAsync(civ, audio, control, codec, lifetime);
        }
        finally
        {
            if (native)
            {
                catSession.Detach();
                await device.InvalidateNativeSessionAsync();
            }
        }
    }

    private async Task SuperviseMediaAsync(IcomLanCivSocket civ, IcomLanAudioSocket audio,
        IcomLanControlConnection control, IcomLanAudioCodec codec, CancellationTokenSource lifetime)
    {
        var pump = RunAudioToMediaAsync(audio, (int)control.NegotiatedRxRate,
            codec, lifetime.Token);
        var scope = RunScopeToBusAsync(civ, lifetime.Token);
        var txPump = RunTxPumpAsync(lifetime.Token);
        var finished = await Task.WhenAny(pump, scope, txPump, audio.MaintenanceTask,
            control.MaintenanceTask, civ.MaintenanceTask, civ.QueryFailureTask);
        try { await finished; }
        finally
        {
            lifetime.Cancel();
            if (finished != pump)
                await StopMediaPumpAsync(pump, lifetime.Token);
            if (finished != scope)
                await StopMediaPumpAsync(scope, lifetime.Token);
            if (finished != txPump)
                await StopMediaPumpAsync(txPump, lifetime.Token);
        }
    }
    private async Task StopMediaPumpAsync(Task pump, CancellationToken ct)
    {
        try { await pump; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            logger.LogDebug("Native Icom media pump stopped with its session.");
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Native Icom media pump failed while closing its session.");
        }
    }
}
