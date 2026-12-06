using System;
using System.Drawing;
using System.Linq;

namespace SkyRoof.SSTV
{
  /// <summary>
  /// Bounded-memory, live 48-kHz AF SSTV receive pipeline for the extended
  /// MMSSTV raster families. Retains eight seconds of pre-VIS audio so a
  /// header can be detected after its stop bit, then scans each subsequent
  /// line as it arrives. Emits immutable bitmap copies every 12 lines.
  /// No radio CAT writes, no TX device access.
  /// </summary>
  public sealed class SstvLiveRasterReceiver : IDisposable
  {
    private const int Rate = 48000;
    private const int RingLength = Rate * 8;
    private readonly float[] ring = new float[RingLength];
    private SstvAfToneDiscriminator demod = new();
    private int write, available, lineFill;
    private long streamSamples, lastDetectionSamples;
    internal void ResetStream() { Reset(); streamSamples = lastDetectionSamples = 0; }
    private float[] lineFrequencies = Array.Empty<float>();
    private Bitmap? picture;
    private SstvTxModeProfile? profile;
    private SstvVisModeIdentity identity;
    private int lineIndex;
    private double offsetHz;
    private int pendingRasterSamples;
    private SstvTxModeProfile? armedMode;
    private SstvManualSyncAcquisition? manualSync;
    private long manualStartSample;
    private SstvNativeRasterRenderer nativeRenderer = new();
    private SstvRasterTiming activeTiming;
    private SstvLineSyncClock? lineClock;
    private int expectedLineSamples;
    private long capturedLineSamples;
    public double ManualClockPpm { get; set; }
    public bool AutoSlant { get; set; }
    public bool AutoResync { get; set; }
    public SstvSyncClockSnapshot SyncClock => lineClock?.Snapshot ?? default;
    private bool autoFrequencyCorrection = true;
    public bool AutoFrequencyCorrection
    {
      get => autoFrequencyCorrection;
      set
      {
        autoFrequencyCorrection = value;
        if (!value) offsetHz = 0;
      }
    }

    public void ShiftReference(int deltaHz)
    {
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
      profile = mode;
      ConfigureRasterTiming(mode);
      picture = new Bitmap(mode.Width, mode.Height);
      offsetHz = 0;
    }

    public void Process(ReadOnlySpan<float> af)
    {
      if (disposed) throw new ObjectDisposedException(nameof(SstvLiveRasterReceiver));
      if (profile != null)
      {
        ConsumeRaster(af);
        streamSamples += af.Length;
        return;
      }

      for (int i = 0; i < af.Length; i++)
      {
        ring[write++] = af[i];
        if (write == RingLength) write = 0;
        if (available < RingLength) available++;
      }
      streamSamples += af.Length;
      if (armedMode is { } selected && manualSync is { } acquisition)
      {
        long? anchor = acquisition.Push(af);
        if (anchor.HasValue)
        {
          long absolute = manualStartSample + anchor.Value;
          int begin = (int)Math.Clamp(absolute - (streamSamples - available), 0, available);
          float[] saved = Snapshot();
          ForceMode(selected);
          FrameStarted?.Invoke(new(Math.Max(0, absolute - 64), selected, false));
          ConsumeRaster(saved.AsSpan(begin));
        }
        return;
      }
      if (streamSamples < 48000 ||
          streamSamples - lastDetectionSamples < 24000)
        return;
      lastDetectionSamples = streamSamples;

      var snapshot = Snapshot();
      SstvVisModeIdentity? found = SstvVisModeIdentifier.DetectAudio(snapshot);
      if (!found.HasValue) return;
      if (found.Value.Profile.Native != null)
      {
        // SkySignals already owns Robot/PD real-time decoding. Do not
        // emit a duplicate or try to apply RGB scan timing to its modes.
        available = write = 0;
        return;
      }

      demod = new SstvAfToneDiscriminator();
      identity = found.Value;
      profile = identity.Profile;
      long headerStart = streamSamples - available + (long)Math.Round(identity.LeadingAudio.TotalMilliseconds * 48);
      FrameStarted?.Invoke(new(Math.Max(0, headerStart - 64 - 240), profile, true));
      ConfigureRasterTiming(profile);
      picture = new Bitmap(profile.Width, profile.Height);
      lineIndex = lineFill = 0;
      offsetHz = AutoFrequencyCorrection ? identity.FrequencyOffsetHz : 0;
      double headerMs = identity.Profile.Rgb is { } rgb
        ? 910 + (rgb.Layout == SstvRgbTxLayout.Scottie ? 9 : 0)
        : identity.Profile.Extra!.HeaderMs;
      int start = checked((int)Math.Round(
        (identity.LeadingAudio.TotalMilliseconds + headerMs) * 48));
      pendingRasterSamples = Math.Max(0, start - snapshot.Length);
      if (start < snapshot.Length)
        ConsumeRaster(snapshot.AsSpan(start));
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
        lineFrequencies[lineFill++] =
          (float)(demod.Process(af[i]) - offsetHz);
        if (lineFill == expectedLineSamples) CompleteLine();
      }
    }

    private void CompleteLine()
    {
      var mode = profile ?? throw new InvalidOperationException("No active SSTV raster.");
      var image = picture ?? throw new InvalidOperationException("Missing SSTV raster bitmap.");
      float[] line = lineFrequencies.AsSpan(0, expectedLineSamples).ToArray();
      ObserveSync(line);
      int nominal = NominalLineSamples();
      if (line.Length != nominal)
        line = SstvOfflineRasterDecoder.ResampleFrequencyLine(line, nominal);
      if (mode.Native != null) nativeRenderer.Render(image, mode, lineIndex, line);
      else SstvOfflineRasterDecoder.RenderLine(image, mode, lineIndex, line);

      capturedLineSamples += expectedLineSamples;
      lineIndex++;
      lineFill = 0;
      bool done = lineIndex >= activeTiming.Lines;
      if (done || lineIndex % 12 == 0)
      {
        Bitmap frame = new Bitmap(image);
        try { ImageReady?.Invoke(frame, mode.Name, done, -offsetHz); }
        catch { frame.Dispose(); throw; }
        if (ImageReady == null) frame.Dispose();
      }
      if (done) Reset();
      else expectedLineSamples = NextLineSamples();
    }

    private void ObserveSync(float[] line)
    {
      var measurement = SstvLineSyncMeasurement.Measure(line, activeTiming);
      if (measurement is not { } sync) return;
      lineClock?.Observe(lineIndex, capturedLineSamples + sync.PhaseSamples);
      if (AutoFrequencyCorrection)
        offsetHz = Math.Clamp(offsetHz + .22 * sync.FrequencyErrorHz, -400, 400);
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
      lineFill = lineIndex = pendingRasterSamples = 0;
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
