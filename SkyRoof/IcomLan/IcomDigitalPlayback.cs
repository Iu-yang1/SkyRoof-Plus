using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SkyRoof;

// Shared local digital audio output. Native mode never opens a Windows
// endpoint or sends data through the microphone gain/AGC queue.
internal sealed class IcomDigitalPlayback : IDisposable
{
    private readonly MMDeviceEnumerator? enumerator;
    private readonly MMDevice? endpoint;
    private readonly WasapiOut? player;
    private readonly IcomNativeWaveform? waveform;
    private readonly TaskCompletionSource<Exception?> stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<Exception?> Completion => waveform?.Completion ?? stopped.Task;
    internal double PositionSeconds => waveform?.PositionSeconds ??
        (player == null ? 0 : (double)player.GetPosition() / player.OutputWaveFormat.AverageBytesPerSecond);

    internal IcomDigitalPlayback(StationRuntimeState? runtime, string deviceId, IWaveProvider source)
    {
        if (deviceId == IcomNativeWaveform.DeviceId)
        {
            if (source.WaveFormat.SampleRate != 48000 || source.WaveFormat.Channels != 1 ||
                source.WaveFormat.BitsPerSample != 16 || source.WaveFormat.Encoding != WaveFormatEncoding.Pcm)
                throw new InvalidDataException("Native Icom TX requires PCM16 mono at 48 kHz.");
            var capture = runtime?.DirectLanMediaOwner?.Capture ??
                throw new InvalidOperationException("Start the authenticated Icom LAN/WLAN audio session first.");
            using var pcm = new MemoryStream();
            byte[] buffer = new byte[96000];
            int n;
            while ((n = source.Read(buffer, 0, buffer.Length)) > 0) pcm.Write(buffer, 0, n);
            waveform = capture.ReserveDigitalWaveform(pcm.ToArray());
        }
        else
        {
            try
            {
                enumerator = new MMDeviceEnumerator();
                endpoint = enumerator.GetDevice(deviceId);
                if (endpoint.State != DeviceState.Active || endpoint.DataFlow != DataFlow.Render)
                    throw new InvalidOperationException("Selected TX audio endpoint is unavailable.");
                player = new WasapiOut(endpoint, AudioClientShareMode.Shared, false, 100);
                player.Init(source);
                player.PlaybackStopped += (_, e) => stopped.TrySetResult(e.Exception);
            }
            catch
            {
                Dispose();
                throw;
            }
        }
    }

    internal void Play()
    {
        if (waveform != null) waveform.Start();
        else if (player is not null) player.Play();
    }

    internal void Stop()
    {
        if (waveform != null) waveform.Stop();
        else player?.Stop();
    }

    public void Dispose()
    {
        waveform?.Dispose();
        player?.Dispose();
        endpoint?.Dispose();
        enumerator?.Dispose();
    }
}
