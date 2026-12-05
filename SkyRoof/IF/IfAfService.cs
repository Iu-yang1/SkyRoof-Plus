using System;
using System.Buffers;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Serilog;
using VE3NEA;
using SkyRoof;
using SkyRoof.AFC;

namespace SkyRoof.IF
{
  public readonly record struct IfAfStatus(bool Running, IfAfMode Mode,
    long InputSamples, long OutputSamples, long DroppedBlocks,
    long ClippedSamples, DateTime LastInputUtc, double InputRmsDbfs,
    double ProcessingQueueLagMs, string Detail,
    int RequestedRenderPeriodMs, bool RenderRunning,
    string VirtualDeviceStatus, long OutputUnderrunSamples,
    double OutputRmsDbfs = double.NaN,
    double OutputPeakBeforeLimitDbfs = double.NaN,
    long LastBlockClippedSamples = 0,
    double AppliedAfGainDb = double.NaN,
    double PeakReductionDb = 0,
    long PeakLimitedBlocks = 0,
    double DspBlockProcessingMs = double.NaN);

  /// <summary>Single-owner 48-kHz IF WASAPI stream; fans out unmodified IF
  /// to AFC and SSTV synchronously and produces filtered AF on a separate
  /// bounded worker for VAC. No downstream processor opens the same device
  /// when it can subscribe to this service.</summary>
  public sealed partial class IfAfService : IDisposable
  {
    private InputSoundcard<float>? capture;
    private AfcHardwareIfCapture? hardwareCapture;
    private readonly AfcSoftwareIfTimeline softwareTuning=new();
    internal void SetAfcSoftwareTuning(AfcSoftwareIfTuning? tuning)
    { if(tuning is { } value)softwareTuning.Record(value);else softwareTuning.Clear(); }
    private OutputSoundcard<float> vac = new(samplingRate: 48000,
      latencyMilliseconds: 40, padSilenceOnUnderrun: true);
    private string? resolvedRenderId;
    private string virtualDeviceStatus = "Not probed";
    private Channel<Frame>? queue;
    private CancellationTokenSource? cancel;
    private Task? worker;
    private Task? networkFlushTask;
    private readonly object networkSync = new();
    private readonly IcomNetworkIfPcmPipeline networkPcm = new();
    private IfAfInputSource activeInputSource = IfAfInputSource.UsbAudio;
    private long lastProcessingLagUs;
    private IfAfSettings? settings;
    private int requestedMode;
    private int generation;
    private long inputSamples, outputSamples, dropped, clipped;
    private long lastUtcTicks;
    private double lastRmsDbfs = double.NegativeInfinity;
    private double lastOutputRmsDbfs = double.NegativeInfinity;
    private double lastOutputPeakBeforeLimitDbfs = double.NegativeInfinity;
    private long lastBlockClippedSamples;
    private long peakLimitedBlocks;
    private double lastAppliedAfGainDb;
    private double lastPeakReductionDb;
    private double lastDspBlockMs;
    private string detail = "Stopped";
    private bool disposed;
    public event EventHandler<DataEventArgs<float>>? RawIfAvailable;
    public event Action<RawIfPcmFrame>? RawIfFrameAvailable;
    /// <summary>Post-demodulation, post-leveler 48-kHz mono RX PCM;
    /// delivered synchronously before the rented AF buffer is returned.
    /// Consumers must copy the data before returning from this event.
    /// Does not include virtual-cable transport, endpoint mix or TX audio.</summary>
    public event EventHandler<DataEventArgs<float>>? DemodulatedAfAvailable;
    private readonly record struct Frame(float[] Data, DateTime Utc,
      int Version, long FirstSampleIndex, bool Discontinuity = false);

    // A missing 10-ms chunk does not exceed the 250-ms timestamp tolerance.
    internal static bool FramesContinuous(long expectedStart, long actualStart) =>
      expectedStart < 0 || expectedStart == actualStart;

    // A running WASAPI capture/render pair does not imply a living decoder.
    // Surface a worker that failed during startup as a stopped pipeline.
    public bool IsRunning =>
      (activeInputSource == IfAfInputSource.AuthenticatedLanIf
        ? Interlocked.Read(ref lastUtcTicks) > 0 &&
          DateTime.UtcNow.Ticks - Interlocked.Read(ref lastUtcTicks) <
            TimeSpan.FromSeconds(2).Ticks
        : (capture?.IsRunning == true || hardwareCapture?.IsRunning == true)) &&
      vac.IsRunning && worker?.IsCompleted == false;
    public string? InputDeviceId => settings?.InputDeviceId;
    public string? VacRenderDeviceId => resolvedRenderId;
    public AudioChannelChoice CaptureChannel => settings?.CaptureChannel ?? AudioChannelChoice.Left;
    public IfAfStatus Status => new(IsRunning, (IfAfMode)Volatile.Read(ref requestedMode),
      Interlocked.Read(ref inputSamples), Interlocked.Read(ref outputSamples),
      Interlocked.Read(ref dropped), Interlocked.Read(ref clipped),
      new DateTime(Math.Max(0, Interlocked.Read(ref lastUtcTicks)), DateTimeKind.Utc),
      Volatile.Read(ref lastRmsDbfs),
      Interlocked.Read(ref lastProcessingLagUs) / 1000.0, detail,
      vac.RequestedLatencyMs, vac.IsRunning, virtualDeviceStatus,
      vac.UnderrunSamples,
      Volatile.Read(ref lastOutputRmsDbfs),
      Volatile.Read(ref lastOutputPeakBeforeLimitDbfs),
      Interlocked.Read(ref lastBlockClippedSamples),
      Volatile.Read(ref lastAppliedAfGainDb),
      Volatile.Read(ref lastPeakReductionDb),
      Interlocked.Read(ref peakLimitedBlocks),
      Volatile.Read(ref lastDspBlockMs));

    public void Apply(IfAfSettings config, IfAfMode mode)
    {
      ObjectDisposedException.ThrowIf(disposed, this);
      ArgumentNullException.ThrowIfNull(config);
      Stop();
      if (!config.Enabled) return;
      if (config.InputSource == IfAfInputSource.UsbAudio &&
          string.IsNullOrWhiteSpace(config.InputDeviceId))
        throw new InvalidOperationException("Select the USB IF capture endpoint.");
      if (!Enum.IsDefined(config.InputSource))
        throw new ArgumentOutOfRangeException(nameof(config),
          "Unsupported IF input source.");
      if (!Enum.IsDefined(typeof(IfAfLatencyPreset), config.LatencyPreset) ||
          !Enum.IsDefined(typeof(IfAfAudioRoute), config.AudioRoute))
        throw new ArgumentOutOfRangeException(nameof(config),
          "Invalid IF-AF audio route or buffer preset.");
      var signed = config.AudioRoute == IfAfAudioRoute.AutoSignedCable
        ? IfAfSignedCableDiscovery.Detect()
        : default;
      virtualDeviceStatus = config.AudioRoute == IfAfAudioRoute.AutoSignedCable
        ? signed.Status
        : "Operator-selected virtual render endpoint (capture pair not verified)";
      string? outputId = IfAfSettings.ResolveRenderEndpoint(config.AudioRoute,
        config.VacRenderDeviceId, signed.RenderId);
      // This recording end belongs to WSJT-X; using it as IF creates feedback.
      if (config.InputSource == IfAfInputSource.UsbAudio &&
          config.AudioRoute == IfAfAudioRoute.AutoSignedCable &&
          string.Equals(config.InputDeviceId, signed.CaptureId,
            StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException(
          "IF capture must not be the virtual cable recording endpoint. Select the IC-9700 / IC-705 / IC-905 USB 12-kHz IF recording device.");
      if (config.AudioRoute == IfAfAudioRoute.AutoSignedCable && !signed.Ready)
        throw new InvalidOperationException(signed.Status +
          " Get VB-CABLE from https://vb-audio.com/Cable/ or use ExistingVirtualCable.");
      if (string.IsNullOrWhiteSpace(outputId))
        throw new InvalidOperationException("Choose a virtual audio render device.");
      if (!Enum.IsDefined(typeof(IfAfSsbBandwidth), config.SsbBandwidth) ||
          !Enum.IsDefined(typeof(IfAfCwBandwidth), config.CwBandwidth) ||
          !Enum.IsDefined(typeof(IfAfFmBandwidth), config.FmBandwidth) ||
          config.FmGainDb is < -40 or > 12 ||
          config.SsbGainDb is < -40 or > 24 ||
          config.CwGainDb is < -40 or > 24 ||
          config.SsbCwAgcTargetDbfs is < -36 or > -12 ||
          config.SsbCwAgcMaxGainDb is < 0 or > 36 ||
          config.FmVoiceSquelchDbfs is < -95 or > -10 ||
          config.FmNoiseOpenDbfs is < -90 or > 20 ||
          !Enum.IsDefined(typeof(IfAfFmSquelchSource), config.FmSquelchSource) ||
          !Enum.IsDefined(typeof(IfAfFmVoiceProcessing), config.FmVoiceProcessing) ||
          !Enum.IsDefined(typeof(IfAfSsbVoiceNotch), config.SsbVoiceNotch) ||
          !Enum.IsDefined(typeof(IfAfSsbNoiseReduction), config.SsbNoiseReduction))
        throw new ArgumentOutOfRangeException(nameof(config),
          "Invalid mode filter preset or output gain.");
      IfAfFilterSettings.ValidateAll(config.EffectiveSsbLowHz,
        config.EffectiveSsbHighHz, config.EffectiveCwCenterHz,
        config.EffectiveCwBandwidthHz, config.EffectiveFmIfCutoffHz,
        config.EffectiveFmAfCutoffHz);
      // Never play the demodulated receive audio into a radio's TX CODEC.
      var vacEntry = Soundcard.ListDevices(NAudio.CoreAudioApi.DataFlow.Render);
      AudioDeviceEntry? target = Array.Find(vacEntry,
        x => string.Equals(x.Id, outputId, StringComparison.Ordinal));
      if (target == null ||
          target.Name.Contains("USB Audio CODEC", StringComparison.OrdinalIgnoreCase) ||
          target.Name.Contains("ICOM", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException(
          "Choose a dedicated virtual cable RENDER endpoint, not the radio USB TX device.");
      settings = new IfAfSettings
      {
        Enabled = config.Enabled,
        InputSource = config.InputSource,
        InputDeviceId = config.InputDeviceId,
        CaptureChannel = config.CaptureChannel,
        Mode = config.Mode,
        VacRenderDeviceId = config.VacRenderDeviceId,
        AudioRoute = config.AudioRoute,
        LatencyPreset = config.LatencyPreset,
        SsbGainDb = config.SsbGainDb,
        CwGainDb = config.CwGainDb,
        FmGainDb = config.FmGainDb,
        SsbCwAgcEnabled = config.SsbCwAgcEnabled,
        SsbCwAgcTargetDbfs = config.SsbCwAgcTargetDbfs,
        SsbCwAgcMaxGainDb = config.SsbCwAgcMaxGainDb,
        SsbBandwidth = config.SsbBandwidth,
        CwBandwidth = config.CwBandwidth,
        FmBandwidth = config.FmBandwidth,
        FmVoiceProcessing = config.FmVoiceProcessing,
        FmVoiceHighpassEnabled = config.FmVoiceHighpassEnabled,
        FmFadeBlankerEnabled = config.FmFadeBlankerEnabled,
        FmSquelchSource = config.FmSquelchSource,
        FmNoiseOpenDbfs = config.FmNoiseOpenDbfs,
        FmVoiceSquelchEnabled = config.FmVoiceSquelchEnabled,
        FmVoiceSquelchDbfs = config.FmVoiceSquelchDbfs,
        SsbVoiceNotch = config.SsbVoiceNotch,
        SsbNoiseReduction = config.SsbNoiseReduction
      };
      Volatile.Write(ref requestedMode, (int)mode);
      activeInputSource = config.InputSource;
      lock (networkSync) networkPcm.Reset();
      int version = ++generation;
      Interlocked.Exchange(ref inputSamples, 0);
      Interlocked.Exchange(ref outputSamples, 0);
      Interlocked.Exchange(ref dropped, 0);
      Interlocked.Exchange(ref clipped, 0);
      Interlocked.Exchange(ref lastProcessingLagUs, 0);
      Interlocked.Exchange(ref lastBlockClippedSamples, 0);
      Interlocked.Exchange(ref peakLimitedBlocks, 0);
      Volatile.Write(ref lastAppliedAfGainDb, 0);
      Volatile.Write(ref lastPeakReductionDb, 0);
      Volatile.Write(ref lastDspBlockMs, 0);
      Volatile.Write(ref lastRmsDbfs, double.NegativeInfinity);
      Volatile.Write(ref lastOutputRmsDbfs, double.NegativeInfinity);
      Volatile.Write(ref lastOutputPeakBeforeLimitDbfs, double.NegativeInfinity);
      detail = "Starting";
      // 8 x ~10-ms IF chunks caps queueing to ~80 ms. A stalled
      // consumer drops excess frames instead of accumulating seconds of
      // stale audio, which would ruin fast satellite receive tracking.
      var next = Channel.CreateBounded<Frame>(new BoundedChannelOptions(8)
      {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait
      });
      var source = new CancellationTokenSource();
      queue = next;
      cancel = source;
      vac.Dispose();
      vac = new OutputSoundcard<float>(samplingRate: 48000,
        latencyMilliseconds: (int)config.LatencyPreset,
        padSilenceOnUnderrun: true);
      resolvedRenderId = outputId;
      if (config.InputSource == IfAfInputSource.UsbAudio)
      {
        capture = new InputSoundcard<float>(config.InputDeviceId, 48000,
          captureBufferMilliseconds: 20, readerBlockSizeSamples: 480,
          channelChoice: config.CaptureChannel, idleSleepMilliseconds: 2);
        capture.SamplesAvailable += CaptureSamples;
      }
      try
      {
        vac.SetDeviceId(outputId);
        vac.Volume = 1;
        vac.Enabled = true;
        if (!vac.IsRunning) throw new InvalidOperationException("Virtual audio playback unavailable.");
        worker = Task.Run(() => RunAsync(next.Reader, source.Token, version,
          settings!));
        if (config.InputSource == IfAfInputSource.AuthenticatedLanIf)
          networkFlushTask = Task.Run(() => FlushNetworkIfAsync(source.Token));
        if (capture != null)
        {
          int channel=config.CaptureChannel==AudioChannelChoice.Mix?-1:config.CaptureChannel==AudioChannelChoice.Right?1:0;
          try
          {
            hardwareCapture=AfcHardwareIfCapture.TryStart(config.InputDeviceId!,false,channel,
              frame=>PublishUsbFrame(frame.Samples,frame.EndUtc,frame.Discontinuity,frame.FirstSampleIndex,frame.HardwareTimestamp),
              ex=>Log.Warning(ex,"Timestamped shared IF capture ended"));
          }
          catch(Exception ex) { Log.Warning(ex,"Timestamped shared IF unavailable; using existing capture"); }
          if(hardwareCapture==null)
          {
            capture.Enabled=true;
            if(!capture.IsRunning)throw new InvalidOperationException("USB IF capture unavailable.");
          }
        }
        detail = config.InputSource == IfAfInputSource.AuthenticatedLanIf
          ? "Awaiting authenticated Icom Direct LAN/WLAN IF audio; " +
            "start the Direct LAN Spectrum source and select IF at the radio"
          : $"48-kHz USB IF -> {target.Name}, render period {(int)config.LatencyPreset} ms";
      }
      catch
      {
        Stop();
        throw;
      }
    }

    public void UpdateMode(IfAfMode mode) =>
      Volatile.Write(ref requestedMode, (int)mode);

    private void CaptureSamples(object? sender, DataEventArgs<float> e)
    {
      if(disposed||e.Count<=0)return;
      PublishUsbFrame(e.Data.AsSpan(0,Math.Min(e.Count,e.Data.Length)).ToArray(),e.Utc,false,-1,false);
    }

    private void PublishUsbFrame(float[] data,DateTime utc,bool discontinuity,long deviceIndex,bool hardwareTimestamp)
    {
      var target=queue;
      if(disposed||target==null)return;
      long index=Interlocked.Add(ref inputSamples,data.Length)-data.Length;
      long startIndex=deviceIndex>=0?deviceIndex:index;
      var e=new DataEventArgs<float>{Data=data,Count=data.Length,Utc=utc};
      try { RawIfFrameAvailable?.Invoke(new RawIfPcmFrame(data,utc,startIndex,discontinuity,hardwareTimestamp)); }
      catch(Exception ex) { Log.Warning(ex,"IF continuity-aware consumer failed"); }
      try { RawIfAvailable?.Invoke(this,e); }
      catch(Exception ex) { Log.Warning(ex,"IF shared consumer failed"); }
      Interlocked.Exchange(ref lastUtcTicks,utc.Ticks);
      if(!target.Writer.TryWrite(new Frame(data,utc,generation,startIndex,discontinuity)))
      {
        Interlocked.Increment(ref dropped);
        // Do not hide a fatal decoder exception behind later queue drops.
        if (!detail.StartsWith("IF-AF worker failed:", StringComparison.Ordinal))
          detail = "PCM overrun; decoder will reset on discontinuity";
      }
    }

    private async Task RunAsync(ChannelReader<Frame> reader, CancellationToken stop,
      int version, IfAfSettings audioConfig)
    {
      // DSP construction may throw (for example when a preset and its
      // validation contract disagree). It must be inside the catch below.
      try
      {
        var dsp = new IfAfDemodulator((IfAfMode)Volatile.Read(ref requestedMode),
        audioConfig.EffectiveFmDeviationHz,
        audioConfig.EffectiveSsbLowHz, audioConfig.EffectiveSsbHighHz,
        audioConfig.EffectiveCwCenterHz, audioConfig.EffectiveCwBandwidthHz,
        audioConfig.EffectiveFmIfCutoffHz, audioConfig.EffectiveFmAfCutoffHz,
        audioConfig.FmVoiceProcessing, audioConfig.FmVoiceSquelchEnabled,
        audioConfig.FmVoiceSquelchDbfs, audioConfig.SsbVoiceNotch,
        audioConfig.SsbNoiseReduction,
        audioConfig.FmVoiceHighpassEnabled, audioConfig.FmFadeBlankerEnabled,
        audioConfig.FmSquelchSource, audioConfig.FmNoiseOpenDbfs);
      var leveler = new IfAfAudioLeveler(audioConfig);
      DateTime previous = default;
      int previousSamples = 0;
      long expectedStart = -1;
        await foreach (var frame in reader.ReadAllAsync(stop))
        {
          if (version != generation) return;
          IfAfMode mode = (IfAfMode)Volatile.Read(ref requestedMode);
          if (mode != dsp.Mode) dsp.Configure(mode);
          // Timestamp of captured block is its end. Discontinuities should
          // not splice unrelated IF phases into one decodable WSJT symbol.
          bool discontinuity = frame.Discontinuity ||
            !FramesContinuous(expectedStart, frame.FirstSampleIndex);
          if (previous != default)
          {
            double elapsed = (frame.Utc - previous).TotalSeconds;
            double expected = previousSamples / 48000.0;
            if (elapsed < -0.05 || elapsed > expected + .25)
              discontinuity = true;
          }
          if (discontinuity)
          {
            dsp.Reset();
            leveler.Reset(); // never adapt gain across missing IF samples
          }
          expectedStart = frame.FirstSampleIndex + frame.Data.Length;
          previous = frame.Utc;
          previousSamples = frame.Data.Length;
          double queueLagMs = (DateTime.UtcNow - frame.Utc).TotalMilliseconds;
          if (queueLagMs >= 0 && queueLagMs < 60000)
            Interlocked.Exchange(ref lastProcessingLagUs,
              (long)Math.Round(queueLagMs * 1000));
          // WASAPI copies rented scratch AF before the buffer is returned.
          long startedTicks = Stopwatch.GetTimestamp();
          float[] af = ArrayPool<float>.Shared.Rent(frame.Data.Length);
          var cleanListener = CleanDemodulatedAfAvailable;
          float[]? cleanAf = cleanListener == null ? null :
            ArrayPool<float>.Shared.Rent(frame.Data.Length);
          try
          {
            int count = frame.Data.Length;
            var afcMode=mode switch
            {
              IfAfMode.CwUsb or IfAfMode.CwLsb=>AfcSignalMode.CW,
              IfAfMode.Fm=>AfcSignalMode.FM,
              IfAfMode.Usb or IfAfMode.Lsb=>AfcSignalMode.SSB,
              _=>AfcSignalMode.FT4
            };
            // Use the sample epoch at the beginning of the block, not
            // the processing time. Raw IF subscribers remain unmodified.
            DateTime sampleStart=frame.Utc.AddSeconds(-count/48000.0);
            var tuning=softwareTuning.At(sampleStart,afcMode);
            dsp.SetSoftwareCorrection(tuning.HasValue,tuning?.At(sampleStart)??0,
                tuning?.RateHzPerSecond??0);
            if (cleanAf != null)
            {
              dsp.Process(frame.Data, af.AsSpan(0, count), cleanAf.AsSpan(0, count));
              if (cleanListener != null)
                PublishCleanAf(cleanListener, cleanAf, count, frame.Utc);
            }
            else dsp.Process(frame.Data, af.AsSpan(0, count));
            double inputPower = 0;
            for (int i = 0; i < count; i++)
              inputPower += (double)frame.Data[i] * frame.Data[i];
            // Shared AFC/SSTV raw IF is unaffected by post-demod leveling.
            IfAfLevelResult lev = leveler.Process(af.AsSpan(0, count), mode);
            if (lev.ClippedSamples > 0)
              Interlocked.Add(ref clipped, lev.ClippedSamples);
            if (lev.PeakLimited) Interlocked.Increment(ref peakLimitedBlocks);
            Volatile.Write(ref lastRmsDbfs, 10 *
              Math.Log10(Math.Max(inputPower / count, 1e-15)));
            Volatile.Write(ref lastOutputRmsDbfs, lev.OutputRmsDbfs);
            Volatile.Write(ref lastOutputPeakBeforeLimitDbfs, lev.PreLimitPeakDbfs);
            Volatile.Write(ref lastAppliedAfGainDb, lev.EffectiveGainDb);
            Volatile.Write(ref lastPeakReductionDb, lev.PeakReductionDb);
            Interlocked.Exchange(ref lastBlockClippedSamples, lev.ClippedSamples);
            vac.AddSamples(af, 0, count);
            Interlocked.Add(ref outputSamples, count);
            if (DemodulatedAfAvailable != null)
            {
              var output = new DataEventArgs<float>
              {
                Data = af,
                Count = count,
                Utc = frame.Utc
              };
              try { DemodulatedAfAvailable.Invoke(this, output); }
              catch (Exception ex) { Log.Warning(ex, "IF-AF PCM subscriber failed"); }
            }
          }
          finally
          {
            ArrayPool<float>.Shared.Return(af);
            if (cleanAf != null) ArrayPool<float>.Shared.Return(cleanAf);
            Volatile.Write(ref lastDspBlockMs,
              (Stopwatch.GetTimestamp() - startedTicks) *
              1000.0 / Stopwatch.Frequency);
          }
        }
      }
      catch (OperationCanceledException) when(stop.IsCancellationRequested)
      {
        Log.Debug("IF-AF worker stopped by cancellation");
      }
      catch (Exception ex)
      {
        detail = "IF-AF worker failed: " + ex.Message;
        Log.Error(ex, "IF-AF receiver pipeline failed");
      }
    }

    public void Stop()
    {
      generation++;
      lock (networkSync) networkPcm.Reset();
      activeInputSource = IfAfInputSource.UsbAudio;
      queue?.Writer.TryComplete();
      queue = null;
      cancel?.Cancel();
      cancel = null;
      networkFlushTask = null;
      softwareTuning.Clear();
      hardwareCapture?.Dispose();
      hardwareCapture=null;
      if (capture != null)
      {
        capture.SamplesAvailable -= CaptureSamples;
        capture.Enabled = false;
        capture.Dispose();
        capture = null;
      }
      vac.Enabled = false;
      settings = null;
      resolvedRenderId = null;
      detail = "Stopped";
    }

    public void Dispose()
    {
      if (disposed) return;
      Stop();
      disposed = true;
      vac.Dispose();
    }
  }
}
