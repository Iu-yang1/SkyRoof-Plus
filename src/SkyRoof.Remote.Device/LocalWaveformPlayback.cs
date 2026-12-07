using System.Globalization;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SkyRoof.Remote.Device;

internal interface ILocalWaveformPlayback : IDisposable
{
    Task Completion { get; }
    long RenderedSourceSamples { get; }
    void Start();
    void Stop();
}

// Open the explicit station endpoint before PTT. Never use the default speaker.
internal sealed class LocalWaveformPlayback : ILocalWaveformPlayback
{
    private const string EndpointVariable = "SKYROOF_TX_AUDIO_ENDPOINT";
    private readonly MMDeviceEnumerator enumerator;
    private readonly MMDevice endpoint;
    private readonly RawSourceWaveStream source;
    private readonly WasapiOut player;
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool started;
    private bool disposed;

    internal static bool Configured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EndpointVariable));

    private LocalWaveformPlayback(MMDeviceEnumerator enumerator, MMDevice endpoint,
        RawSourceWaveStream source, WasapiOut player)
    {
        this.enumerator = enumerator;
        this.endpoint = endpoint;
        this.source = source;
        this.player = player;
        player.PlaybackStopped += PlaybackStopped;
    }

    internal static ILocalWaveformPlayback Prepare(byte[] pcm)
    {
        string? id = Environment.GetEnvironmentVariable(EndpointVariable);
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new InvalidOperationException("Station TX audio endpoint not configured.");
        }
        float gain = ReadGain();
        var enumerator = new MMDeviceEnumerator();
        MMDevice? endpoint = null;
        RawSourceWaveStream? source = null;
        WasapiOut? player = null;
        try
        {
            endpoint = enumerator.GetDevice(id);
            if (endpoint.State != DeviceState.Active || endpoint.DataFlow != DataFlow.Render)
                throw new InvalidOperationException("Configured station TX audio endpoint is not active render audio.");
            source = new RawSourceWaveStream(new MemoryStream(pcm, writable: false), new WaveFormat(48000, 16, 1));
            player = new WasapiOut(endpoint, AudioClientShareMode.Shared, false, 100);
            player.Init(new SampleToWaveProvider(new VolumeSampleProvider(source.ToSampleProvider()) { Volume = gain }));
            return new LocalWaveformPlayback(enumerator, endpoint, source, player);
        }
        catch
        {
            player?.Dispose();
            source?.Dispose();
            endpoint?.Dispose();
            enumerator.Dispose();
            throw;
        }
    }

    private static float ReadGain()
    {
        string raw = Environment.GetEnvironmentVariable("SKYROOF_TX_AUDIO_GAIN") ?? "0.35";
        if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
            !float.IsFinite(value) || value < 0 || value > 1)
            throw new ArgumentException("SKYROOF_TX_AUDIO_GAIN must be in [0, 1].");
        return value;
    }

    private void PlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null) completion.TrySetException(e.Exception);
        else if (source.Position < source.Length)
            completion.TrySetException(new IOException("Station audio playback ended before the entire waveform."));
        else completion.TrySetResult();
    }

    public Task Completion => completion.Task;
    public long RenderedSourceSamples => started ? Math.Clamp((long)Math.Round(
        player.GetPosition() / (double)player.OutputWaveFormat.AverageBytesPerSecond * 48000), 0, source.Length / 2) : 0;
    public void Start()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (started) throw new InvalidOperationException("Waveform playback already started.");
        started = true;
        player.Play();
    }

    public void Stop()
    {
        if (disposed || !started) return;
        completion.TrySetCanceled();
        if (player.PlaybackState != PlaybackState.Stopped) player.Stop();
    }

    public void Dispose()
    {
        if (disposed) return;
        try { Stop(); }
        finally
        {
            disposed = true;
            player.PlaybackStopped -= PlaybackStopped;
            try { player.Dispose(); }
            finally
            {
                source.Dispose();
                endpoint.Dispose();
                enumerator.Dispose();
            }
        }
    }
}
