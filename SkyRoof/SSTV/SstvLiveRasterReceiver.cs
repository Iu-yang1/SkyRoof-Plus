using System;
using System.Drawing;
using System.Linq;

namespace SkyRoof.SSTV
{
  internal readonly record struct SstvFrequencyObservation(long SampleIndex, double ShiftedOffsetHz);

  /// <summary>
  /// Bounded-memory, live 48-kHz AF SSTV receive pipeline for the extended
  /// MMSSTV raster families. Retains eight seconds of pre-VIS audio so a
  /// header can be detected after its stop bit, then scans each subsequent
  /// line as it arrives. Emits immutable bitmap copies every 12 lines.
  /// No radio CAT writes, no TX device access.
  /// </summary>
  public sealed partial class SstvLiveRasterReceiver : IDisposable
  {
    private const int Rate = 48000;
    private const int RingLength = Rate * 8;
    private readonly float[] ring = new float[RingLength];
    private SstvAfToneDiscriminator demod = new();
    private SstvAfToneDiscriminator? videoDemod;
    private SstvRxRasterOptions activeRaster;
    private float[] videoFrequencies = Array.Empty<float>();
    public SstvRxRasterOptions RasterOptions { get; set; }
    private int write, available, lineFill;
    private long streamSamples, lastDetectionSamples;
    internal void ResetStream() { Reset(); streamSamples = lastDetectionSamples = 0; lastHeaderSample = -1000000; lastSyncClock = default; ReceivedRows = 0; }
    private float[] lineFrequencies = Array.Empty<float>();
    private Bitmap? picture;
    private SstvTxModeProfile? profile;
    private int lineIndex;
    private double offsetHz;
    private int pendingRasterSamples;
    private long lastHeaderSample = -1000000;
    private readonly SstvAutomaticSyncClassifier autoSync = new();
    private int missedSyncs;
    private SstvTxModeProfile? armedMode;
    private SstvManualSyncAcquisition? manualSync;
    private long manualStartSample;
    private SstvNativeRasterRenderer nativeRenderer = new();
    private SstvRasterTiming activeTiming;
    private SstvLineSyncClock? lineClock;
    private int expectedLineSamples;
    private long capturedLineSamples;
    private long rasterFirstSample;
    private bool changedDuringLine;
    internal SstvFrequencyObservation? LatestFrequencyObservation { get; private set; }
    public double ManualClockPpm { get; set; }
    public bool AutoSlant { get; set; }
    public bool AutoResync { get; set; }
    public bool AutoStartBySync { get; set; }
    public bool AutoRestart { get; set; }
    public bool AutoStop { get; set; }
    public bool ManagedNative { get; set; }
    public int ReceivedRows { get; private set; }
    public event Action<SstvSyncClockSnapshot>? SyncObserved;
    public event Action<string>? ReceiveStateChanged;
    private SstvSyncClockSnapshot lastSyncClock;
    public SstvSyncClockSnapshot SyncClock => lineClock?.Snapshot ?? lastSyncClock;
    private bool autoFrequencyCorrection = true;
    public bool AutoFrequencyCorrection
    {
      get => autoFrequencyCorrection;
      set
      {
        autoFrequencyCorrection = value;
        if (!value && offsetHz != 0) { offsetHz = 0; changedDuringLine = lineFill != 0; LatestFrequencyObservation = null; }
      }
    }

    public void ShiftReference(int deltaHz)
    {
      autoSync.Reset();
      LatestFrequencyObservation = null;
      changedDuringLine = lineFill != 0;
      if (IsDecoding && AutoFrequencyCorrection)
        offsetHz = Math.Clamp(offsetHz + deltaHz, -500, 500);
      else if (!IsDecoding)
      {
        available = write = 0;
        lastDetectionSamples = streamSamples;
        if (armedMode is { } selected)
        {
          manualSync = new SstvManualSyncAcquisition(SstvRasterTiming.For(selected));
          manualStartSample = streamSamples;
        }
      }
    }
    private bool disposed;

    public event Action<Bitmap, string, bool, double>? ImageReady;
    internal event Action<SstvRxFrameAnchor>? FrameStarted;
    public bool IsDecoding => profile != null;
    public string CurrentMode => profile?.Name ?? armedMode?.Name ?? "";
    public bool IsWaitingForSync => armedMode != null;

    public void ArmMode(SstvTxModeProfile mode)
    {
      ArgumentNullException.ThrowIfNull(mode);
      Reset();
      var timing = SstvRasterTiming.For(mode);
      if (timing.SyncMs <= 0)
      {
        ForceMode(mode);
        FrameStarted?.Invoke(new(Math.Max(0, streamSamples - 64), mode, false));
        return;
      }
      armedMode = mode;
      manualSync = new SstvManualSyncAcquisition(timing);
      manualStartSample = streamSamples;
    }
    public double CorrectionHz => -offsetHz;

    /// <summary>
    /// Operator fallback when VIS is lost to fading. The operator should
    /// click at the start of the next picture/row; phase/slant correction
    /// remains an independent acquisition problem.
    /// </summary>
    public void ForceMode(SstvTxModeProfile mode)
    {
      ArgumentNullException.ThrowIfNull(mode);
      Reset();
      demod = new SstvAfToneDiscriminator();
      activeRaster = RasterOptions;
      activeRaster.Validate();
      videoDemod = new SstvAfToneDiscriminator(activeRaster, video: true);
      profile = mode;
      ReceivedRows = 0;
      rasterFirstSample = streamSamples;
      ConfigureRasterTiming(mode);
      picture = new Bitmap(mode.Width, mode.Height);
      offsetHz = 0;
    }

    public void Process(ReadOnlySpan<float> af)
    {
      if (disposed) throw new ObjectDisposedException(nameof(SstvLiveRasterReceiver));
      long blockStart = streamSamples;
      streamSamples += af.Length;
      AppendSearchAudio(af);
      if (profile != null)
      {
        if (AutoRestart && TryStartVis(true)) return;
        ConsumeRaster(af);
        return;
      }
      if (armedMode is { } selected && manualSync is { } acquisition)
      {
        long? anchor = acquisition.Push(af);
        if (anchor.HasValue) BeginAtSync(selected, manualStartSample + anchor.Value);
        return;
      }
      if (TryStartVis(false)) return;
      if (AutoStartBySync && autoSync.Push(af, blockStart) is { } match && (ManagedNative || match.Mode.Native == null))
        BeginAtSync(match.Mode, match.StartSample);
    }

    private void AppendSearchAudio(ReadOnlySpan<float> af)
    {
      foreach (float sample in af)
      {
        ring[write++] = sample;
        if (write == RingLength) write = 0;
        if (available < RingLength) available++;
      }
    }

    private void BeginAtSync(SstvTxModeProfile selected, long absolute)
    {
      int begin = (int)Math.Clamp(absolute - (streamSamples - available), 0, available);
      float[] saved = Snapshot();
      ForceMode(selected);
      rasterFirstSample = streamSamples - saved.Length + begin;
      FrameStarted?.Invoke(new(Math.Max(0, absolute - 64), selected, false));
      ReceiveStateChanged?.Invoke("sync-acquired");
      ConsumeRaster(saved.AsSpan(begin));
    }

    private bool TryStartVis(bool receiving)
    {
      if (streamSamples < 48000 || streamSamples - lastDetectionSamples < 24000) return false;
      lastDetectionSamples = streamSamples;
      var snapshot = Snapshot();
      var found = SstvVisModeIdentifier.DetectAudio(snapshot);
      if (found is not { } identity) return false;
      long headerStart = streamSamples - available + (long)Math.Round(identity.LeadingAudio.TotalMilliseconds * 48);
      if (headerStart <= lastHeaderSample + 480 || (receiving && pendingRasterSamples > 0)) return false;
      lastHeaderSample = headerStart;
      if (identity.Profile.Native != null && !ManagedNative)
      {
        if (receiving) Reset();
        available = write = 0;
        autoSync.Reset();
        return false;
      }
      StartFromVis(identity, snapshot, headerStart);
      return true;
    }

    private void StartFromVis(SstvVisModeIdentity identity, float[] snapshot, long headerStart)
    {
      ForceMode(identity.Profile);
      FrameStarted?.Invoke(new(Math.Max(0, headerStart - 64 - 240), identity.Profile, true));
      offsetHz = AutoFrequencyCorrection ? identity.FrequencyOffsetHz : 0;
      int start = checked((int)Math.Round(
        (identity.LeadingAudio.TotalMilliseconds + SstvRasterTiming.HeaderMs(identity.Profile)) * 48));
      rasterFirstSample = streamSamples - snapshot.Length + start;
      pendingRasterSamples = Math.Max(0, start - snapshot.Length);
      ReceiveStateChanged?.Invoke("vis-acquired");
      if (start < snapshot.Length) ConsumeRaster(snapshot.AsSpan(start));
    }

    private float[] Snapshot()
    {
      var snapshot = new float[available];
      int from = (write - available + RingLength) % RingLength;
      for (int i = 0; i < available; i++)
        snapshot[i] = ring[(from + i) % RingLength];
      return snapshot;
    }

    private void ConsumeRaster(ReadOnlySpan<float> af)
    {
      int skip = Math.Min(pendingRasterSamples, af.Length);
      pendingRasterSamples -= skip;
      if (skip < af.Length) ProcessRaster(af[skip..]);
    }

    private void ConfigureRasterTiming(SstvTxModeProfile mode)
    {
      activeTiming = SstvRasterTiming.For(mode);
      lastSyncClock = default;
      lineClock = new SstvLineSyncClock(activeTiming.LineMs * 48);
      capturedLineSamples = 0;
      expectedLineSamples = NextLineSamples();
    }

    private int NominalLineSamples()
    {
      double ms = activeTiming.LineMs;
      return checked((int)(Math.Round((lineIndex + 1) * ms * 48) -
                           Math.Round(lineIndex * ms * 48)));
    }

    private int NextLineSamples()
    {
      var fit = SyncClock;
      double ppm = AutoSlant && fit.Locked ? fit.ClockPpm : ManualClockPpm;
      double scaledPeriod = activeTiming.LineMs * 48 * (1 + ppm / 1e6);
      double length = Math.Round((lineIndex + 1) * scaledPeriod) -
        Math.Round(lineIndex * scaledPeriod);
      if (AutoResync && fit.Observations >= 2 && lineClock is { } clock)
      {
        double error = clock.Predict(lineIndex) - capturedLineSamples;
        length += Math.Clamp(error, -144, 144);
      }
      return Math.Clamp((int)Math.Round(length), 2, Rate * 3);
    }

    private void ProcessRaster(ReadOnlySpan<float> af)
    {
      for (int i = 0; i < af.Length && profile != null; i++)
      {
        if (lineFrequencies.Length < expectedLineSamples)
          lineFrequencies = new float[expectedLineSamples];
        if (videoDemod != null)
        {
          if (videoFrequencies.Length < expectedLineSamples) videoFrequencies = new float[expectedLineSamples];
          videoFrequencies[lineFill] = (float)(videoDemod.Process(af[i]) - offsetHz);
        }
        double tone = demod.Process(af[i]);
        // A missing carrier must not be interpreted as a narrow-mode sync pulse.
        lineFrequencies[lineFill++] = (float)(!demod.HasTone && activeTiming.SyncHz == 1900
          ? 2172 : tone - offsetHz);
        if (lineFill == expectedLineSamples) CompleteLine();
      }
    }

    private void CompleteLine()
    {
      var mode = profile ?? throw new InvalidOperationException("No active SSTV raster.");
      var image = picture ?? throw new InvalidOperationException("Missing SSTV raster bitmap.");
      float[] line = lineFrequencies.AsSpan(0, expectedLineSamples).ToArray();
      bool sync = ObserveSync(line);
      missedSyncs = sync ? 0 : missedSyncs + 1;
      if (AutoStop && activeTiming.SyncMs > 0 && missedSyncs >= 12 && lineIndex >= 12)
      {
        lastSyncClock = SyncClock;
        ReceiveStateChanged?.Invoke("sync-lost");
        Reset();
        return;
      }
      if (videoDemod != null) line = videoFrequencies.AsSpan(0, expectedLineSamples).ToArray();
      int nominal = NominalLineSamples();
      if (line.Length != nominal)
        line = SstvOfflineRasterDecoder.ResampleFrequencyLine(line, nominal);
      if (mode.Native != null) nativeRenderer.Render(image, mode, lineIndex, line, activeRaster);
      else SstvOfflineRasterDecoder.RenderLine(image, mode, lineIndex, line, activeRaster);

      capturedLineSamples += expectedLineSamples;
      lineIndex++;
      ReceivedRows = Math.Min(mode.Height, (int)Math.Round((double)lineIndex / activeTiming.Lines * mode.Height));
      SyncObserved?.Invoke(SyncClock);
      lineFill = 0;
      changedDuringLine = false;
      bool done = lineIndex >= activeTiming.Lines;
      if (done || lineIndex % 12 == 0)
      {
        Bitmap frame = new Bitmap(image);
        try { ImageReady?.Invoke(frame, mode.Name, done, -offsetHz); }
        catch { frame.Dispose(); throw; }
        if (ImageReady == null) frame.Dispose();
      }
      if (done) { lastSyncClock = SyncClock; ReceiveStateChanged?.Invoke("completed"); Reset(); }
      else expectedLineSamples = NextLineSamples();
    }

    private bool ObserveSync(float[] line)
    {
      var measurement = SstvLineSyncMeasurement.Measure(line, activeTiming);
      if (measurement is not { } sync) return false;
      bool accepted = lineClock?.Observe(lineIndex, capturedLineSamples + sync.PhaseSamples) == true;
      if (accepted && !changedDuringLine && SyncClock.Observations >= 4)
      {
        double center = (activeTiming.SyncAtMs + activeTiming.SyncMs / 2) * 48 + sync.PhaseSamples;
        long sample = rasterFirstSample + capturedLineSamples + (long)Math.Round(Math.Clamp(center, 0, line.Length - 1));
        LatestFrequencyObservation = new(sample, offsetHz + sync.FrequencyErrorHz);
      }
      if (AutoFrequencyCorrection)
        offsetHz = Math.Clamp(offsetHz + .22 * sync.FrequencyErrorHz, -400, 400);
      return accepted;
    }

    /// <summary>Finalize a recorded stream without fabricating missing raster lines.</summary>
    public void FinishReplay()
    {
      if (profile is { } mode && picture is { } image && ReceivedRows > 0)
      {
        Bitmap frame = new Bitmap(image);
        try { ImageReady?.Invoke(frame, mode.Name, true, -offsetHz); }
        catch { frame.Dispose(); throw; }
        if (ImageReady == null) frame.Dispose();
        lastSyncClock = SyncClock;
        ReceiveStateChanged?.Invoke("end-of-recording");
      }
      Reset();
    }

    public void Reset()
    {
      picture?.Dispose();
      picture = null;
      profile = null;
      armedMode = null;
      manualSync = null;
      nativeRenderer = new();
      lineClock = null;
      missedSyncs = 0;
      autoSync.Reset();
      lineFill = lineIndex = pendingRasterSamples = 0;
      LatestFrequencyObservation = null;
      changedDuringLine = false;
      offsetHz = 0;
      available = write = 0;
      lastDetectionSamples = streamSamples;
      // Detection ring is cleared at a session epoch boundary.
    }

    public void Dispose()
    {
      disposed = true;
      Reset();
    }
  }
}
