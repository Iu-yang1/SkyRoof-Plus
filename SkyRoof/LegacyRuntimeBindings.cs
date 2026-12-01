using MathNet.Numerics;
using VE3NEA;

namespace SkyRoof;

internal sealed record LegacyRuntimeBindings(
    Func<Slicer.Mode> DownlinkMode,
    Func<bool> IsPlayingRecording,
    Action<DataEventArgs<float>> DigitalAudio,
    Action<DataEventArgs<float>> RecordAudio,
    Action<DataEventArgs<Complex32>> RecordIq,
    Action<DataEventArgs<Complex32>> TelemetryIq,
    Action<DataEventArgs<Complex32>> ReplayIq,
    Action ApplyRotatorSettings,
    Action<Action> Post,
    Action<bool> SetPtt,
    Action ReleasePtt);

internal sealed record CatRuntimeBindings(
    Func<RadioLink> Link,
    Func<bool> EmbeddedRunning,
    Action ApplyEmbeddedSettings,
    Action StatusChanged,
    Action<long, DateTime> AfcReadback,
    Action RxTuned,
    Action TxTuned);

internal sealed record AutoSelectionBindings(
    Action<EventHandler> SubscribeSelection,
    Func<bool> PanelOpen,
    Func<bool> IsTracking,
    Action StopTracking,
    Action<SatellitePass?> Track,
    Action<SatnogsDbSatellite> SelectSatellite,
    Action<SatnogsDbTransmitter> SelectTransmitter,
    Action<Action> Post,
    Action ShowOverrideWarning);
