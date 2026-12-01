using Google.Protobuf;
using NAudio.Wave;
using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;
using System.Security.Cryptography;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class RemoteSstvDialog
{
    private CancellationTokenSource? txCancellation;

    private async Task SendAsync()
    {
        if (txCancellation is not null) return;
        if (txImage is null || modes.SelectedItem is not SstvTxModeProfile mode)
            throw new InvalidOperationException("Load an image and choose a mode.");
        using var bitmap = new Bitmap(txImage);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        txCancellation = source;
        try
        {
            status.Text = "Encoding and sealing SSTV waveform";
            var waveform = await Task.Run(() => EncodeImage(bitmap, mode, source.Token), source.Token);
            var radio = await client.ReadRadioAsync(source.Token);
            source.Token.ThrowIfCancellationRequested();
            status.Text = $"Uploading waveform · {radio.TxFrequencyHz:N0} Hz · {radio.TxMode}";
            var receipt = await client.PlayWaveformAsync(waveform, radio.TxFrequencyHz, radio.TxMode, source.Token);
            if (!IsDisposed) status.Text = $"TX {receipt.State} · {receipt.SourceSamples} samples";
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        { if (!IsDisposed) status.Text = "TX cancellation requested; check radio RX readback."; }
        catch (Grpc.Core.RpcException error) when (source.IsCancellationRequested && error.StatusCode == Grpc.Core.StatusCode.Cancelled)
        { if (!IsDisposed) status.Text = "TX cancellation requested; check radio RX readback."; }
        finally { txCancellation = null; }
    }

    private Task StopTxAsync()
    {
        txCancellation?.Cancel();
        return Task.CompletedTask;
    }

    private static EncodedWaveform EncodeImage(Bitmap bitmap, SstvTxModeProfile mode, CancellationToken token)
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            SstvRgbWaveExporter.Export(bitmap, mode, path, token);
            using var wave = new WaveFileReader(path);
            if (wave.WaveFormat.SampleRate != 48000 || wave.WaveFormat.Channels != 1 ||
                wave.WaveFormat.BitsPerSample != 16 || wave.TotalTime.TotalSeconds > SstvTxPolicy.MaximumAudioDurationSeconds)
                throw new InvalidDataException("Unexpected SSTV waveform format or duration.");
            byte[] pcm = new byte[checked((int)wave.Length)];
            wave.ReadExactly(pcm);
            token.ThrowIfCancellationRequested();
            return new EncodedWaveform { Pcm16 = ByteString.CopyFrom(pcm), SampleRate = 48000,
                Sha256 = Convert.ToHexString(SHA256.HashData(pcm)) };
        }
        finally { File.Delete(path); }
    }
}
