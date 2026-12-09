using System.Drawing;
using System.Drawing.Imaging;
using SkyRoof.Remote.Ipc;
using SkyRoof.SSTV;
using MathNet.Numerics;
using VE3NEA.SkySSTV;

namespace SkyRoof.Remote.Dsp;

internal sealed class TelemetrySstvAssembler : IDisposable
{
    private readonly SstvDecoder _decoder = new();
    private readonly TelemetryAfskFmIqConverter _audio = new(3300);
    private bool _flushed;
    private readonly bool _offlineReplay;
    private Complex32 _priorIq;
    private bool _hasPriorIq;
    private readonly SstvLiveRasterReceiver _raster = new();
    private readonly SstvAfFrequencyShifter _shift = new();
    private readonly SstvReceiveSpectrum _spectrum = new();
    private TelemetryRxConfiguration _config;
    private readonly Action<object>? _status;
    private string _rasterKey = "";
    private double? _rasterStartSeconds;
    private readonly string _observationSession = Guid.NewGuid().ToString("N");
    private long _samplesReceived;
    private long _observedIndex = -1;
    private int _observedShift;
    private object? _observedCoordinate;
    private DateTime _sampleEndUtc;
    private readonly SstvRxAudioBuffer _recording = new();
    private readonly Dictionary<int, long> _lastPreview = new();

    internal TelemetrySstvAssembler(Action<TelemetryMediaProduct> publish, TelemetryRxConfiguration? config = null,
        Action<object>? status = null, bool offlineReplay = false)
    {
        _offlineReplay = offlineReplay;
        _config = config?.Clone() ?? new();
        // The managed raster needs AF, not complex RF samples. Only an offline
        // attempt opts into this route; the existing live IQ path is unchanged.
        if (_offlineReplay && RequiresManagedIq(_config)) _config.SstvManagedNative = true;
        _status = status;
        _raster.FrameStarted += anchor =>
        {
            _recording.Mark(anchor);
            _rasterKey = "sstv-raster:" + Guid.NewGuid().ToString("N");
            _rasterStartSeconds = anchor.StartSample / 48000.0;
        };
        _raster.ImageReady += (image, mode, final, offset) => PublishRaster(image, mode, final, offset, publish);
        _raster.ReceiveStateChanged += state => _status?.Invoke(new { state = "sstv-state", detail = state, config = _config });
        _decoder.ImageCompleted += image => PublishImage(image, publish);
        _decoder.ImageUpdated += image => PublishImage(image, publish);
        ConfigureRaster(true);
    }

    internal void ApplySettings(TelemetryRxConfiguration config)
    {
        int delta = config.SstvAfShiftHz - _config.SstvAfShiftHz;
        bool arm = config.SstvManualMode != _config.SstvManualMode;
        if (config.SstvManagedNative != _config.SstvManagedNative)
        {
            _decoder.Flush();
            arm = true;
        }
        _config = config.Clone();
        if (delta != 0) _raster.ShiftReference(delta);
        ConfigureRaster(arm);
    }

    private void ConfigureRaster(bool arm)
    {
        _raster.ManagedNative = _config.SstvManagedNative;
        _raster.AutoFrequencyCorrection = !_config.HasSstvAfc || _config.SstvAfc;
        _raster.ManualClockPpm = _config.SstvClockPpm;
        _raster.AutoSlant = _config.SstvAutoSlant;
        _raster.AutoResync = _config.SstvAutoResync;
        _raster.AutoStartBySync = _config.SstvAutoStartSync;
        _raster.AutoRestart = _config.SstvAutoRestart;
        _raster.AutoStop = _config.SstvAutoStop;
        _raster.RasterOptions = new(_config.SstvFilterPreset, _config.SstvBlackOffsetHz, _config.SstvWhiteOffsetHz);
        if (!arm) return;
        if (_config.SstvManualMode.Length == 0) _raster.Reset();
        else
        {
            var mode = SstvTxModeProfile.All.FirstOrDefault(x => x.Name == _config.SstvManualMode)
                ?? throw new ArgumentException("Unknown manual SSTV mode.");
            _raster.ArmMode(mode);
        }
    }

    private void PublishRaster(Bitmap image, string mode, bool final, double offset, Action<TelemetryMediaProduct> publish)
    {
        using (image)
        using (var output = new MemoryStream())
        {
            image.Save(output, ImageFormat.Png);
            publish(new("png", output.ToArray(), $"SSTV {mode} · {image.Width}×{image.Height}",
                _raster.ReceivedRows, image.Height, final && _raster.ReceivedRows == image.Height, _rasterKey, final, _rasterStartSeconds));
            if (final && _config.SstvSaveAudio) PublishRecording(mode, publish);
        }
    }

    private void PublishRecording(string mode, Action<TelemetryMediaProduct> publish)
    {
        var capture = _recording.Snapshot();
        if (capture.Anchor == null || capture.Pcm.Length == 0) return;
        publish(new("wav", capture.ToWav(), $"SSTV raw AF · {mode} · {capture.Pcm.Length / 48000.0:F1}s",
            capture.Pcm.Length, capture.Pcm.Length, true, _rasterKey + ":audio", StartSeconds: capture.FirstSample / 48000.0));
    }

    private void PublishImage(SstvImageEvent image, Action<TelemetryMediaProduct> publish)
    {
            if (image.ValidRows <= 0 || _raster.IsDecoding || _raster.IsWaitingForSync || _config.SstvManagedNative) return;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (image.Final) _lastPreview.Remove(image.ImageId);
            else
            {
                if (_lastPreview.TryGetValue(image.ImageId, out long last) &&
                    System.Diagnostics.Stopwatch.GetElapsedTime(last, now) < TimeSpan.FromSeconds(1)) return;
                _lastPreview[image.ImageId] = now;
            }
            using var bitmap = image.Image.ToBitmap();
            using var output = new MemoryStream();
            bitmap.Save(output, ImageFormat.Png);
            int received = image.Planes?.RowRendered.Count(row => row) ?? image.ValidRows;
            publish(new("png", output.ToArray(), $"SSTV {image.Mode} · {image.Image.Width}×{image.Image.Height}",
                received, image.Image.Height, image.Final && received == image.Image.Height,
                "sstv:" + image.ImageId, image.Final, image.StartSeconds));
    }

    internal void PushAudio(ReadOnlySpan<float> samples, DateTime sampleEndUtc = default)
    {
        _samplesReceived += samples.Length;
        _sampleEndUtc = sampleEndUtc;
        _recording.Append(samples);
        float[] corrected = new float[samples.Length];
        int at = 0;
        foreach (float sample in samples)
            corrected[at++] = _shift.Process(float.IsFinite(sample) ? sample : 0, _config.SstvAfShiftHz);
        _raster.Process(corrected);
        _spectrum.Push(corrected, PublishSpectrum);
        if (!_config.SstvManagedNative) _decoder.Process(_audio.Convert(corrected));
    }

    private void PublishSpectrum(float[] levels) => _status?.Invoke(new
    {
        state = "sstv-spectrum", config = _config, levels,
        mode = _raster.CurrentMode, rows = _raster.ReceivedRows, afcHz = _raster.CorrectionHz,
        sync = _raster.SyncClock, observation = FrequencyObservation()
    });

    private object? FrequencyObservation()
    {
        if (_sampleEndUtc == default || _raster.LatestFrequencyObservation is not { } observation)
        {
            _observedIndex = -1;
            _observedCoordinate = null;
            return null;
        }
        long age = _samplesReceived - observation.SampleIndex;
        if (age is < 0 or > 240000) return null;
        if (_observedIndex == observation.SampleIndex && _observedShift == _config.SstvAfShiftHz) return _observedCoordinate;
        var utc = _sampleEndUtc.AddSeconds(-age / 48000.0);
        _observedIndex = observation.SampleIndex;
        _observedShift = _config.SstvAfShiftHz;
        return _observedCoordinate = new { session = _observationSession, sampleIndex = observation.SampleIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
            sampleUtcMs = new DateTimeOffset(utc).ToUnixTimeMilliseconds(),
            rawOffsetHz = observation.ShiftedOffsetHz - _config.SstvAfShiftHz };
    }

    private static bool RequiresManagedIq(TelemetryRxConfiguration c) =>
        c.SstvManagedNative || c.SstvManualMode.Length > 0 || c.SstvAutoStartSync ||
        c.SstvAfShiftHz != 0 || c.SstvClockPpm != 0 || c.SstvAutoSlant ||
        c.SstvAutoResync || c.SstvAutoRestart || c.SstvAutoStop ||
        c.SstvFilterPreset != 0 || c.SstvBlackOffsetHz != 0 ||
        c.SstvWhiteOffsetHz != 0 || c.SstvSaveAudio;

    internal void PushIq(ReadOnlySpan<Complex32> samples)
    {
        if (!_offlineReplay || !_config.SstvManagedNative)
        {
            _decoder.Process(samples);
            return;
        }

        // Phase-difference FM discriminator, continuous across blocks.
        // 3300 Hz matches the existing AF -> FM bridge's normalization.
        var af = new float[samples.Length];
        for (int n = 0; n < samples.Length; n++)
        {
            var x = samples[n];
            if (_hasPriorIq)
            {
                double re = x.Real * _priorIq.Real + x.Imaginary * _priorIq.Imaginary;
                double im = x.Imaginary * _priorIq.Real - x.Real * _priorIq.Imaginary;
                double value = Math.Atan2(im, re) * 48000 / (2 * Math.PI * 3300);
                af[n] = double.IsFinite(value) ? (float)Math.Clamp(value, -1, 1) : 0;
            }
            _priorIq = x;
            _hasPriorIq = true;
        }
        PushAudio(af);
    }

    internal void Flush()
    {
        if (_flushed) return;
        _flushed = true;
        if (_offlineReplay && _config.SstvManagedNative) _raster.FinishReplay();
        else _decoder.Flush();
    }

    public void Dispose()
    {
        Flush();
        _decoder.Dispose();
        _raster.Dispose();
    }
}
