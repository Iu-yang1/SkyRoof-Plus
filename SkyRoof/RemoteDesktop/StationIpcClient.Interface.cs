using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

// UI and operation workflows use a single typed contract across transports.
internal interface IStationClient : IDisposable
{
    Task<StationRuntimeIdentity> IdentifyAsync(CancellationToken token);
    Task<StationDiagnostics> DiagnoseAsync(CancellationToken token);
    Task<DeviceSnapshot> ReadRadioAsync(CancellationToken token);
    Task<DeviceSnapshot> SetRadioAsync(DeviceOperation operation, long frequency, string mode, CancellationToken token);
    Task<RotatorPosition> ReadRotatorAsync(CancellationToken token);
    Task<RotatorPosition> PointAsync(double az, double el, CancellationToken token);
    Task<RotatorPosition> StopAsync(CancellationToken token);
    Task<TrackingJobStatus> TrackingAsync(CancellationToken token);
    Task<int> ImportAdifAsync(IReadOnlyList<QsoRecord> records, Action<int> progress, CancellationToken token);
    Task<AfcSessionStatus> OpenAfcAsync(AfcOpenRequest request, CancellationToken token);
    Task<AfcSessionStatus> UpdateAfcAsync(AfcUpdateRequest request, CancellationToken token);
    Task<AfcSessionStatus> CloseAfcAsync(string id, CancellationToken token);
    Task<AfcEndpointList> StationIfEndpointsAsync(CancellationToken token);
    Task<AfcCaptureStatus> StartStationAfcAsync(AfcCaptureStart request, CancellationToken token);
    Task<AfcCaptureStatus> StationAfcAsync(CancellationToken token);
    Task<AfcCaptureStatus> RetargetStationAfcAsync(AfcCaptureTarget request, CancellationToken token);
    Task<AfcCaptureStatus> StopStationAfcAsync(CancellationToken token);
    Task<CwRadioStatus> ReadCwAsync(CancellationToken token);
    Task<CwRadioStatus> SetCwSpeedAsync(double wpm, CancellationToken token);
    Task<CwSendReceipt> SendCwAsync(string text, CancellationToken token);
    Task<QsoRecord> SaveQsoAsync(QsoRecord record, CancellationToken token);
    Task<QsoSearchResult> SearchQsoAsync(QsoSearch request, CancellationToken token);
    Task<QsoAdif> ExportQsoAsync(QsoSearch request, CancellationToken token);
    AsyncServerStreamingCall<StationSignalFrame> Subscribe(StationSignalKind kind, CancellationToken token);
    Task<TxPcmReceipt> PushPcmAsync(string transaction, ulong epoch, ulong sequence, byte[] pcm, CancellationToken token);
    Task<CwRxConfiguration> ConfigureCwAsync(CwRxConfiguration config, CancellationToken token);
    Task<CwHistoryReply> ReadCwHistoryAsync(CancellationToken token);
    Task<Q65RxConfiguration> ConfigureQ65Async(Q65RxConfiguration config, CancellationToken token);
    Task<TelemetryRxConfiguration> ConfigureTelemetryAsync(TelemetryRxConfiguration config, CancellationToken token);
    Task<EncodedWaveform> EncodeFt4Async(Ft4EncodeRequest request, CancellationToken token);
    Task<NativeDigitalWaveform> EncodeNativeDigitalAsync(NativeDigitalEncodeRequest request, CancellationToken token);
    Task<NativeDigitalRxConfiguration> ConfigureNativeDigitalAsync(NativeDigitalRxConfiguration request, CancellationToken token);
    Task<Q65EncodedWaveform> EncodeQ65Async(Q65EncodeRequest request, CancellationToken token);
    Task<TimedTxReceipt> TimedTxAsync(EncodedWaveform waveform, long hz, long target, CancellationToken token);
    Task<OfflineAfDecodeResult> DecodeOfflineAfAsync(OfflineAfDecodeRequest request, CancellationToken token);
    Task<DeviceSnapshot> ManualPttAsync(DeviceOperation operation, string transaction, CancellationToken token, string audioSource = "");
    bool OwnsPtt(DeviceSnapshot snapshot, string transaction);
    Task<DeviceSnapshot> ReleaseSessionAsync(CancellationToken token);
    Task<StationRecordingStatus> StartStationRecordingAsync(StationSignalKind kind, CancellationToken token, bool resumeAfterRestart = false);
    Task<StationRecordingStatus> StationRecordingAsync(CancellationToken token);
    Task<StationRecordingStatus> StopStationRecordingAsync(CancellationToken token, string expectedId = "");
    Task<StationRecordingListResult> ListStationRecordingsAsync(string cursor, CancellationToken token);
    Task<StationRecordingDeleteResult> DeleteStationRecordingAsync(string name, CancellationToken token);
    Task<long> CopyStationRecordingAsync(string name, Stream destination, IProgress<long>? progress, CancellationToken token);
    Task<TelemetryIqReceipt> ReplayIqAsync(Stream source, CancellationToken token, int inputRate = 48000, double offsetHz = 0);
    Task<CatalogSearchResult> SearchCatalogAsync(string query, CancellationToken token);
    Task<GroundTrackResult> GroundTrackAsync(GroundTrackRequest request, CancellationToken token);
    Task<PassSearchResult> PlanPassesAsync(PassSearchRequest request, CancellationToken token);
    Task<TrackingSnapshot> PredictAsync(TrackingRequest request, CancellationToken token);
    Task<TrackingJobStatus> StartTrackingAsync(TrackingRequest request, bool resume, CancellationToken token);
    Task<TrackingJobStatus> TuneTrackingAsync(TrackingJobTune request, CancellationToken token);
    Task<TrackingJobStatus> StopTrackingAsync(string jobId, CancellationToken token);
    Task<RotatorPosition> ParkAsync(RotatorParkRequest request, CancellationToken token);
    Task<AutoQsoStatus> StartAutoQsoJobAsync(AutoQsoStart request, CancellationToken token);
    Task<AutoQsoStatus> ActiveAutoQsoJobAsync(CancellationToken token);
    Task<AutoQsoEvents> AutoQsoJobEventsAsync(string jobId, long after, CancellationToken token);
    Task<AutoQsoStatus> StopAutoQsoJobAsync(string jobId, CancellationToken token);
    Task<QsoSyncResult> SyncQsoAsync(QsoSyncRequest request, CancellationToken token);
    AsyncDuplexStreamingCall<OfflineQ65Slot, OfflineQ65SlotResult> DecodeOfflineQ65(CancellationToken token);
    Task<DeviceSnapshot> SetDualWatchAsync(bool enabled, CancellationToken token);
}
