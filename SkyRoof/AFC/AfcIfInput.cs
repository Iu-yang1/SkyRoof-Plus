using System;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using VE3NEA;
using SkyRoof.IF;

namespace SkyRoof.AFC
{
  /// <summary>True 12-kHz IF PCM input, independent of the CW AF decoder.</summary>
  public sealed partial class AfcIfInput : IDisposable
  {
    private InputSoundcard<float> input = new(
      captureBufferMilliseconds: 40, readerBlockSizeSamples: 1600,
      channelChoice: AudioChannelChoice.Left);
    private AudioChannelChoice captureChannel = AudioChannelChoice.Left;
    private readonly LoopbackInputSoundcard loopback = new();
    private IfAfService? sharedIf;
    private AfcHardwareIfCapture? hardwareCapture;
    private readonly object sync = new();
    private readonly object displayGate = new();
    private readonly AfcIfDisplayAnalyzer displayAnalyzer = new();
    private int displayBusy;
    private int acquisitionPreset = (int)AfcAcquisitionPreset.Adaptive;
    private long lastDisplayMs;
    private volatile bool displayEnabled;
    public bool DisplayEnabled
    {
      get => displayEnabled;
      set => displayEnabled = value;
    }
    public event Action<AfcIfDisplayFrame>? DisplayFrameAvailable;

    /// <summary>Changes the strategy without reopening USB IF. Discards
    /// previously buffered windows so that the next estimate is fresh.</summary>
    public void SetAcquisitionPreset(AfcAcquisitionPreset preset)
    {
      if (!Enum.IsDefined(typeof(AfcAcquisitionPreset), preset))
        throw new ArgumentOutOfRangeException(nameof(preset));
      preset=AfcProductionPresets.Normalize(preset);
      lock (sync)
      {
        if (acquisitionPreset == (int)preset) return;
        acquisitionPreset = (int)preset;
        generation++;
        buffer.Clear();
        lastResultUtc = default;
        latestObservation = null;
        lastAnalysisMs = 0;
      }
    }

    public AfcAcquisitionPreset AcquisitionPreset
    {
      get { lock (sync) return (AfcAcquisitionPreset)acquisitionPreset; }
    }

    public void ConfigureDisplay(bool blackmanHarris, bool haloReduction,
      double smoothingMs)
    {
      lock (displayGate)
        displayAnalyzer.Configure(blackmanHarris, haloReduction, smoothingMs);
    }
    private readonly AfcPcmRing buffer = new();
    private int busy;
    private int used => buffer.Used;
    private long generation, lastAnalysisMs;
    private long sharedNextSample = -1;
    private DateTime lastUtc, lastSourceUtc;
    private long totalSamples, scheduledAnalyses, completedAnalyses, failedAnalyses;
    private DateTime lastResultUtc;
    private AfcObservation? latestObservation;
    private bool disposed;

    /// <summary>
    /// Pipeline health independent from display FFT; a visible spectrum does
    /// not prove that a 0.5–2 second AFC measurement was ever completed.
    /// </summary>
    public readonly record struct PipelineStatus(
      long Samples, int BufferedSamples, long Scheduled, long Completed,
      long Failed, DateTime LastMeasurementUtc, AfcObservation? LastObservation);

    public PipelineStatus Diagnostics
    {
      get
      {
        lock (sync) return new(totalSamples, used, scheduledAnalyses,
          completedAnalyses, failedAnalyses, lastResultUtc, latestObservation);
      }
    }

    /// <summary>
    /// Audio callback times can repeat when the device reports several
    /// adjacent blocks with the same timestamp resolution. Such duplicates
    /// are not new PCM generations and must not discard the IF accumulator.
    /// A genuine backwards jump is still recognized as a discontinuity.
    /// </summary>
    internal static DateTime NormalizePacketUtc(DateTime incoming,
      DateTime previousNormalized, DateTime previousSource, int samples,
      out bool discontinuity)
    {
      return AfcPcmRing.NormalizePacketUtc(incoming,previousNormalized,previousSource,samples,out discontinuity);
    }
    private AfcSignalProcessing processor = new();
    private AfcSignalMode mode;
    private bool pilot, echoMeasurement;
    private double targetOffset;
    private readonly AfcTrackingHintTimeline trackingHints=new();
    private long trackingHintGeneration=-1;

    public void SetTrackingHint(double hz,double coordinateHz=double.NaN,DateTime utc=default,
      double coordinateRate=0,double predictionRate=0)
    {
      lock(sync)
      {
        if(trackingHintGeneration!=generation)trackingHints.Clear();
        trackingHintGeneration=generation;
        trackingHints.Record(new(utc==default?DateTime.UtcNow:utc,hz,coordinateHz,coordinateRate,predictionRate));
      }
    }

    internal bool UsesSharedIf => sharedIf!=null;

    public event Action<AfcObservation>? ObservationAvailable;
    public bool IsRunning => hardwareCapture?.IsRunning == true || input.IsRunning || loopback.IsRunning ||
      sharedIf?.IsRunning == true;
    public long Generation { get { lock (sync) return generation; } }
    public string DeviceName => sharedIf?.IsRunning == true
      ? "Shared USB 12 kHz IF" : hardwareCapture?.IsRunning == true ? hardwareCapture.DeviceName : loopback.IsRunning ? loopback.GetDisplayName()
        : input.GetDisplayName();

    public AfcIfInput()
    {
      input.Retry = true;
      loopback.Retry = true;
      input.SamplesAvailable += OnSamples;
      loopback.SamplesAvailable += OnSamples;
    }

    public void Start(string? device, double referenceHz,
      AfcSignalMode signalMode, bool ssbPilot, double offset,
      AfcIfSource source = AfcIfSource.WasapiCapture, string? loopbackDevice = null,
      AudioChannelChoice ifChannel = AudioChannelChoice.Left)
    {
      ObjectDisposedException.ThrowIf(disposed, this);
      if (source == AfcIfSource.WasapiCapture && string.IsNullOrWhiteSpace(device))
        throw new ArgumentException("Select the 12-kHz IF WASAPI input.");
      if (source == AfcIfSource.PlaybackLoopback && string.IsNullOrWhiteSpace(loopbackDevice))
        throw new ArgumentException("Select the remote IF playback endpoint.");
      var newProcessor = new AfcSignalProcessing(48000, referenceHz);
      DetachShared();
      hardwareCapture?.Dispose();
      hardwareCapture=null;
      input.Enabled = false;
      loopback.Enabled = false;
      if (source == AfcIfSource.WasapiCapture && ifChannel != captureChannel)
      {
        // The channel selector is part of the WASAPI reader pipeline.
        // Recreate it only on an explicit operator channel change.
        input.SamplesAvailable -= OnSamples;
        input.Dispose();
        input = new InputSoundcard<float>(
          captureBufferMilliseconds: 40, readerBlockSizeSamples: 1600,
          channelChoice: ifChannel) { Retry = true };
        input.SamplesAvailable += OnSamples;
        captureChannel = ifChannel;
      }
      if (source == AfcIfSource.PlaybackLoopback)
        loopback.SetDeviceId(loopbackDevice);
      else input.SetDeviceId(device);
      lock (sync)
      {
        generation++;
        buffer.Clear();
        lastUtc = lastSourceUtc = default;
        lastResultUtc = default;
        latestObservation = null;
        totalSamples = scheduledAnalyses = completedAnalyses = failedAnalyses = 0;
        lastDisplayMs = 0;
        processor = newProcessor;
        mode = signalMode;
        pilot = ssbPilot;
        targetOffset = offset;
        echoMeasurement = false;
      }
      int channel=source==AfcIfSource.PlaybackLoopback||ifChannel==AudioChannelChoice.Mix?-1:
        ifChannel==AudioChannelChoice.Right?1:0;
      string? endpoint=source==AfcIfSource.PlaybackLoopback?loopbackDevice:device;
      try
      {
        if(!string.IsNullOrWhiteSpace(endpoint))
          hardwareCapture=AfcHardwareIfCapture.TryStart(endpoint,
          source==AfcIfSource.PlaybackLoopback,channel,
          frame=>AcceptSamples(frame.Samples,frame.EndUtc,frame.Discontinuity,frame.FirstSampleIndex,frame.HardwareTimestamp),
          ex=>Log.Warning(ex,"Timestamped IF capture interrupted"),retry:true);
      }
      catch(Exception ex) { Log.Warning(ex,"Timestamped IF unavailable; using existing capture"); }
      if(hardwareCapture==null)
      {
        if (source == AfcIfSource.PlaybackLoopback) loopback.Enabled = true;
        else input.Enabled = true;
      }
    }

    public void StartShared(IfAfService hub, double referenceHz,
      AfcSignalMode signalMode, bool ssbPilot, double offset)
    {
      ArgumentNullException.ThrowIfNull(hub);
      if (!hub.IsRunning) throw new InvalidOperationException("Shared IF input stopped");
      Stop();
      lock (sync)
      {
        generation++;
        processor = new AfcSignalProcessing(48000, referenceHz);
        mode = signalMode;
        pilot = ssbPilot;
        targetOffset = offset;
        echoMeasurement = false;
      }
      sharedIf = hub;
      // Reuse the existing IF/AF service's explicit continuity metadata.
      // Legacy RawIfAvailable loses short network gaps and sample indices.
      hub.RawIfFrameAvailable += OnSharedFrame;
    }

    private void DetachShared()
    {
      var hub = sharedIf;
      sharedIf = null;
      if (hub != null) hub.RawIfFrameAvailable -= OnSharedFrame;
      lock(sync) sharedNextSample = -1;
    }

    public void UpdateTarget(AfcSignalMode signalMode, bool ssbPilot, double offset, bool forEchoMeasurement = false)
    {
      lock (sync)
      {
        // NaN is the unrestricted-FM sentinel. Its transitions must
        // invalidate the old measurement generation.
        bool targetChanged = double.IsNaN(offset)
          ? !double.IsNaN(targetOffset)
          : double.IsNaN(targetOffset) || Math.Abs(offset - targetOffset) > .5;
        if (mode != signalMode || pilot != ssbPilot || targetChanged || echoMeasurement != forEchoMeasurement)
        {
          generation++;
          buffer.Clear();
          lastResultUtc = default;
          latestObservation = null;
          scheduledAnalyses = completedAnalyses = failedAnalyses = 0;
          lastAnalysisMs = 0;
        }
        mode = signalMode;
        pilot = ssbPilot;
        targetOffset = offset;
        echoMeasurement = forEchoMeasurement;
      }
    }

    public void InvalidateTarget()
    {
      // Keep WASAPI open, but never reinterpret old PCM as the new satellite,
      // transponder, IF source, or selected CW lane.
      lock (sync)
      {
        generation++;
        buffer.Clear();
        lastUtc = lastSourceUtc = lastResultUtc = default;
        latestObservation = null;
        scheduledAnalyses = completedAnalyses = failedAnalyses = 0;
        lastAnalysisMs = 0;
      }
    }

    public void Stop()
    {
      DetachShared();
      hardwareCapture?.Dispose();
      hardwareCapture=null;
      input.Enabled = false;
      loopback.Enabled = false;
      lock (sync)
      {
        generation++;
        buffer.Clear();
        lastUtc = lastResultUtc = default;
        latestObservation = null;
        scheduledAnalyses = completedAnalyses = failedAnalyses = 0;
        lastAnalysisMs = 0;
      }
    }

    public void Dispose()
    {
      if (disposed) return;
      Stop();
      disposed = true;
      input.SamplesAvailable -= OnSamples;
      loopback.SamplesAvailable -= OnSamples;
      input.Dispose();
      loopback.Dispose();
      lock (displayGate) displayAnalyzer.Dispose();
      GC.SuppressFinalize(this);
    }
  }
}
