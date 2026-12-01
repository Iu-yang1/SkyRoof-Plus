using VE3NEA;

namespace SkyRoof;

public partial class MainForm
{
    private LegacyRuntimeBindings CreateRuntimeBindings() => new(
        () => ctx.FrequencyControl.RadioLink.DownlinkMode,
        () => ctx.RecorderPanel?.isPlayingBack == true,
        e => ctx.Ft4ConsolePanel?.AddSamplesFromSdr(e),
        e => ctx.RecorderPanel?.AddAudioSamples(e),
        e => ctx.RecorderPanel?.AddIqSamples(e),
        e => ctx.TelemetryPanel?.ProcessSamples(e),
        e => ctx.TelemetryPanel?.ProcessReplaySamples(e),
        () => ctx.RotatorControl.ApplySettings(),
        PostRuntimeAction,
        on => ctx.FrequencyControl.SetPtt(on),
        () => ctx.FrequencyControl.ReleaseApplicationPtt());

    private CatRuntimeBindings CreateCatBindings() => new(
        () => ctx.FrequencyControl.RadioLink,
        () => EmbeddedSkyCatRunning,
        ApplyEmbeddedSkyCatSettings,
        ShowCatStatus,
        ctx.FrequencyControl.RecordAfcCatReadback,
        ctx.FrequencyControl.RxTuned,
        ctx.FrequencyControl.TxTuned);

    private AutoSelectionBindings CreateAutoSelectionBindings() => new(
        handler =>
        {
            ctx.SatelliteSelector.SelectedGroupChanged += handler;
            ctx.SatelliteSelector.SelectedSatelliteChanged += handler;
            ctx.SatelliteSelector.SelectedTransmitterChanged += handler;
        },
        () => ctx.AutoSelectionPanel is not null,
        () => ctx.RotatorControl.IsTracking,
        ctx.RotatorControl.StopRotation,
        ctx.RotatorControl.TrackPass,
        ctx.SatelliteSelector.SetSelectedSatellite,
        ctx.SatelliteSelector.SetSelectedTransmitter,
        PostRuntimeAction,
        () => MessageBox.Show(this, "Auto-selection stopped because you changed the selection manually.",
            "Auto Selection", MessageBoxButtons.OK, MessageBoxIcon.Information));

    private void PostRuntimeAction(Action action)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        try { BeginInvoke(action); }
        catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
    }
}
