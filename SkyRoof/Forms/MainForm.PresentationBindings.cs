namespace SkyRoof;

public partial class MainForm
{
    private DesktopPresentationBindings CreatePresentationBindings() => new()
    {
        Owner = this,
        SetPanelOpen = SetPanelMenuOpen,
        UpdateCwConsoleMenuText = UpdateCwConsoleMenuText,
        UpdateIcomDirectLanMeterBar = UpdateIcomDirectLanMeterBar,
        CreateSpectrumAnalyzer = CreateSpectrumAnalyzer,
        DestroySpectrumAnalyzer = DestroySpectrumAnalyzer,
        ConfigureWaterfall = ConfigureWaterfall,
        SetWaterfallSpeed = SetWaterfallSpeed,
        RefreshTimeDisplay = RefreshTimeDisplay,
        ShowCatStatus = ShowCatStatus,
        ShowRotatorStatus = ShowRotatorStatus,
        ShowSatDataStatus = ShowSatDataStatus,
        SetLocation = SetLocation,
        ApplyOutputStreamSettings = ApplyOutputStreamSettings,
        ApplyIfAfSettings = ApplyIfAfSettings,
        ApplyKissServerSettings = ApplyKissServerSettings,
        ApplyAudioSettings = ApplyAudioSettings,
        ShowRotatorManualControl = ShowRotatorManualControl,
        ShowFloatingPanel = ShowFloatingPanel,
        SuggestSdrSettings = SuggestSdrSettings
    };

    private void SetPanelMenuOpen(DesktopPanel panel, bool open)
    {
        var item = panel switch
        {
            DesktopPanel.AutoSelection => AutoSelectionMNU,
            DesktopPanel.CwConsole => CwConsoleMNU,
            DesktopPanel.EarthView => EarthViewMNU,
            DesktopPanel.FrequencyControl => FrequencyControlMNU,
            DesktopPanel.Ft4Console => Ft4ConsoleMNU,
            DesktopPanel.Q65Console => Q65ConsoleMNU,
            DesktopPanel.GroupView => GroupViewMNU,
            DesktopPanel.IcomLanSpectrum => IcomLanSpectrumMNU,
            DesktopPanel.OnvifCamera => OnvifCameraMNU,
            DesktopPanel.QsoEntry => QsoEntryMNU,
            DesktopPanel.QsoScheduler => QsoSchedulerMNU,
            DesktopPanel.SatellitePasses => SatellitePassesMNU,
            DesktopPanel.Recorder => RecorderMNU,
            DesktopPanel.SatelliteDetails => SatelliteDetailsMNU,
            DesktopPanel.SkyView => SkyViewMNU,
            DesktopPanel.Telemetry => TelemetryMNU,
            DesktopPanel.Timeline => TimelineMNU,
            DesktopPanel.Transmitters => TransmittersMNU,
            DesktopPanel.Waterfall => WaterfallMNU,
            _ => throw new ArgumentOutOfRangeException(nameof(panel))
        };
        item.Checked = open;
    }
}
