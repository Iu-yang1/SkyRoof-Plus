using Google.Protobuf;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcClient
{
    public AsyncServerStreamingCall<StationSignalFrame> Subscribe(StationSignalKind kind, CancellationToken token) =>
        signals.Subscribe(new StationSignalRequest { Kind = kind }, cancellationToken: token);

    public Task<TxPcmReceipt> PushPcmAsync(string transaction, ulong epoch, ulong sequence, byte[] pcm, CancellationToken token) =>
        cat.PushTxPcmAsync(new TxPcmChunk
        {
            TransactionId = transaction, SessionId = session, Epoch = epoch,
            Sequence = sequence, Pcm16 = ByteString.CopyFrom(pcm)
        }, deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: token).ResponseAsync;

    public Task<CwRxConfiguration> ConfigureCwAsync(CwRxConfiguration config, CancellationToken token) =>
        dsp.ConfigureCwAsync(config, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: token).ResponseAsync;

    public Task<CwHistoryReply> ReadCwHistoryAsync(CancellationToken token) =>
        dsp.GetCwHistoryAsync(new(), deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: token).ResponseAsync;

    public Task<Q65RxConfiguration> ConfigureQ65Async(Q65RxConfiguration config, CancellationToken token) =>
        dsp.ConfigureQ65Async(config, deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: token).ResponseAsync;

    public Task<TelemetryRxConfiguration> ConfigureTelemetryAsync(TelemetryRxConfiguration config, CancellationToken token) =>
        dsp.ConfigureTelemetryAsync(config, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token).ResponseAsync;

    public Task<EncodedWaveform> EncodeFt4Async(Ft4EncodeRequest request, CancellationToken token) =>
        dsp.EncodeFt4Async(request, deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token).ResponseAsync;

    public Task<NativeDigitalWaveform> EncodeNativeDigitalAsync(NativeDigitalEncodeRequest request, CancellationToken token) =>
        dsp.EncodeNativeDigitalAsync(request, deadline: DateTime.UtcNow.AddSeconds(45), cancellationToken: token).ResponseAsync;

    public Task<NativeDigitalRxConfiguration> ConfigureNativeDigitalAsync(NativeDigitalRxConfiguration request, CancellationToken token) =>
        dsp.ConfigureNativeDigitalAsync(request, deadline: DateTime.UtcNow.AddSeconds(10), cancellationToken: token).ResponseAsync;

    public Task<Q65EncodedWaveform> EncodeQ65Async(Q65EncodeRequest request, CancellationToken token) =>
        dsp.EncodeQ65Async(request, deadline: DateTime.UtcNow.AddSeconds(35), cancellationToken: token).ResponseAsync;

    public Task<TimedTxReceipt> TimedTxAsync(EncodedWaveform waveform, long hz, long target, CancellationToken token) =>
        SendWaveformAsync(waveform, hz, "USB-D", target, false, token);

    public Task<TimedTxReceipt> PlayWaveformAsync(EncodedWaveform waveform, long hz, string mode, CancellationToken token, string? jobId = null) =>
        SendWaveformAsync(waveform, hz, mode, 0, true, token, jobId);

    public Task<TimedTxProgress> ReadTimedTxProgressAsync(string jobId, CancellationToken token) =>
        cat.ReadTimedTxProgressAsync(new() { JobId = jobId, AuthorizedPrincipal = session },
            deadline: DateTime.UtcNow.AddSeconds(2), cancellationToken: token).ResponseAsync;

    private Task<TimedTxReceipt> SendWaveformAsync(EncodedWaveform waveform, long hz, string mode,
        long target, bool immediate, CancellationToken token, string? jobId = null) =>
        cat.RunTimedTxAsync(new TimedTxRequest
        {
            JobId = jobId ?? Guid.NewGuid().ToString("N"), SessionId = session, AuthorizedPrincipal = session,
            FrequencyHz = hz, Mode = mode, TargetUtcNanoseconds = target, StartWhenReady = immediate,
            Pcm16 = waveform.Pcm16, Sha256 = waveform.Sha256
        }, deadline: DateTime.UtcNow.AddMinutes(16), cancellationToken: token).ResponseAsync;
}
