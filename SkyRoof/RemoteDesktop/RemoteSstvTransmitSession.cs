using Google.Protobuf;
using NAudio.Wave;
using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;
using System.Security.Cryptography;

namespace SkyRoof.RemoteDesktop;

// The Station owns the sealed waveform and its PTT transaction. The desktop
// never opens a CAT or audio output device in this mode.
internal sealed class RemoteSstvTransmitSession(IStationClient client) : ISstvTransmitSession
{
    private CancellationTokenSource? stop;
    public bool RequiresPttVerification { get; private set; }
    public bool IsSending => stop is not null;
    public bool VerifyPreviousPttRelease() => !RequiresPttVerification;
    public void RequestStop() => stop?.Cancel();

    internal async Task<DeviceSnapshot> ReadRadioAsync(CancellationToken token)
    {
        var radio = await client.ReadRadioAsync(token);
        if (!radio.ActualPtt && radio.ActiveTransactionId.Length == 0)
            RequiresPttVerification = false;
        return radio;
    }

    public Task SendWavAsync(string wavPath, string outputDeviceId, bool approved,
        Action<string>? status = null, CancellationToken cancellationToken = default) =>
        SendWavAsync(wavPath, outputDeviceId, approved, null, status, cancellationToken);

    internal async Task SendWavAsync(string wavPath, string outputDeviceId, bool approved,
        SstvTransmitSession.RasterProgress? raster, Action<string>? status, CancellationToken cancellationToken)
    {
        if (IsSending) throw new InvalidOperationException("SSTV waveform already active.");
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop = source;
        bool submitted = false;
        try
        {
            var waveform = await Task.Run(() => ReadWaveform(wavPath, source.Token), source.Token);
            var radio = await ReadRadioAsync(source.Token);
            if (RequiresPttVerification)
                throw new InvalidOperationException(SstvTxPolicy.PttReleaseUnconfirmedMessage);
            status?.Invoke($"Station TX · {radio.TxFrequencyHz:N0} Hz · {radio.TxMode}");
            submitted = true;
            string jobId = Guid.NewGuid().ToString("N");
            var sending = client.PlayWaveformAsync(waveform, radio.TxFrequencyHz, radio.TxMode, source.Token, jobId);
            var receipt = await AwaitProgressAsync(sending, jobId, raster, status, source.Token);
            if (receipt.State != "completed")
                throw new IOException("Station waveform: " + receipt.State);
            status?.Invoke($"TX completed · {receipt.SourceSamples} samples");
        }
        catch
        {
            if (submitted)
            {
                RequiresPttVerification = true;
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                    await ReadRadioAsync(timeout.Token);
                }
                catch (Exception error) when (error is Grpc.Core.RpcException or IOException or OperationCanceledException)
                { Serilog.Log.Warning("Station SSTV RX readback unavailable ({Type})", error.GetType().Name); }
            }
            throw;
        }
        finally { stop = null; }
    }

    private async Task<TimedTxReceipt> AwaitProgressAsync(Task<TimedTxReceipt> sending, string jobId,
        SstvTransmitSession.RasterProgress? raster, Action<string>? status, CancellationToken token)
    {
        while (!sending.IsCompleted)
        {
            if (await Task.WhenAny(sending, Task.Delay(500, token)) == sending) break;
            if (token.IsCancellationRequested) break;
            try
            {
                var progress = await client.ReadTimedTxProgressAsync(jobId, token);
                if (progress.State == "preparing") { status?.Invoke("Station preparing sealed waveform"); continue; }
                double seconds = progress.ProcessedSourceSamples / 48000.0;
                string label = progress.PlaybackBackend == "station-wasapi" ? "rendered AF" : "submitted LAN AF";
                string detail = $"Station {progress.State} · {seconds:F1}/{progress.SourceSamples / 48000.0:F1}s {label}";
                status?.Invoke(raster is { } scan
                    ? $"{detail} · {SstvRasterTiming.RenderedRows(scan.Mode, seconds, scan.Options)}/{scan.Mode.Height} rows"
                    : detail);
            }
            catch (Grpc.Core.RpcException error) when (error.StatusCode is Grpc.Core.StatusCode.NotFound or
                Grpc.Core.StatusCode.Unimplemented or Grpc.Core.StatusCode.Unavailable or Grpc.Core.StatusCode.DeadlineExceeded
                or Grpc.Core.StatusCode.Cancelled)
            { /* Progress is optional; the original TX RPC remains authoritative. */ }
        }
        return await sending;
    }

    internal static EncodedWaveform ReadWaveform(string path, CancellationToken token)
    {
        using var wave = new WaveFileReader(path);
        if (wave.WaveFormat.SampleRate != 48000 || wave.WaveFormat.Channels != 1 ||
            wave.WaveFormat.BitsPerSample != 16 ||
            wave.TotalTime.TotalSeconds > SstvTxPolicy.MaximumAudioDurationSeconds)
            throw new InvalidDataException("Unexpected SSTV waveform format or duration.");
        byte[] pcm = new byte[checked((int)wave.Length)];
        wave.ReadExactly(pcm);
        token.ThrowIfCancellationRequested();
        return new EncodedWaveform { Pcm16 = ByteString.CopyFrom(pcm), SampleRate = 48000,
            Sha256 = Convert.ToHexString(SHA256.HashData(pcm)) };
    }

    public void Dispose() => RequestStop();
}
