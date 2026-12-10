using VE3NEA;
using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof;

internal enum DesktopPanel
{
    AutoSelection,
    CwConsole,
    EarthView,
    FrequencyControl,
    Ft4Console,
    GroupView,
    IcomLanSpectrum,
    OnvifCamera,
    QsoEntry,
    QsoScheduler,
    SatellitePasses,
    Recorder,
    SatelliteDetails,
    SkyView,
    Telemetry,
    Timeline,
    Transmitters,
    Waterfall,
    Q65Console,
}

// A presentation-only contract: a panel can notify or open its host without
// depending on MainForm or acquiring a second hardware runtime.
internal sealed class DesktopPresentationBindings
{
    internal required Form Owner { get; init; }
    internal required Action<DesktopPanel, bool> SetPanelOpen { get; init; }
    internal required Action UpdateCwConsoleMenuText { get; init; }
    internal required Action UpdateIcomDirectLanMeterBar { get; init; }
    internal required Action CreateSpectrumAnalyzer { get; init; }
    internal required Action DestroySpectrumAnalyzer { get; init; }
    internal required Action ConfigureWaterfall { get; init; }
    internal required Action SetWaterfallSpeed { get; init; }
    internal required Action RefreshTimeDisplay { get; init; }
    internal required Action ShowCatStatus { get; init; }
    internal required Action ShowRotatorStatus { get; init; }
    internal required Action ShowSatDataStatus { get; init; }
    internal required Action SetLocation { get; init; }
    internal required Action ApplyOutputStreamSettings { get; init; }
    internal required Action ApplyIfAfSettings { get; init; }
    internal required Action ApplyKissServerSettings { get; init; }
    internal required Action ApplyAudioSettings { get; init; }
    internal required Action<Point> ShowRotatorManualControl { get; init; }
    internal required Action<DockContent> ShowFloatingPanel { get; init; }
    internal required Action<SoapySdrDeviceInfo> SuggestSdrSettings { get; init; }
}
