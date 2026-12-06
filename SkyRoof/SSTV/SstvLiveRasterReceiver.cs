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
    public bool IsDecoding => profile != null;
    public string CurrentMode => profile?.Name ?? armedMode?.Name ?? "";
    public bool IsWaitingForSync => armedMode != null;

    public void ArmMode(SstvTxModeProfile mode)
    {
      ArgumentNullException.ThrowIfNull(mode);
      Reset();
      var timing = SstvRasterTiming.For(mode);
      if (timing.SyncMs <= 0) { ForceMode(mode); return; }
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
      activeTiming = SstvRasterTiming.For(mode);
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
      activeTiming = SstvRasterTiming.For(profile);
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

    private int NextLineSamples()
    {
      double ms = activeTiming.LineMs;
      return checked((int)(Math.Round((lineIndex + 1) * ms * 48) -
                           Math.Round(lineIndex * ms * 48)));
    }

    private void ProcessRaster(ReadOnlySpan<float> af)
    {
      for (int i = 0; i < af.Length && profile != null; i++)
      {
        int expected = NextLineSamples();
        if (expected <= 0 || expected > Rate * 3)
        {
          Reset();
          return;
        }
        if (lineFrequencies.Length < expected)
          lineFrequencies = new float[expected];
        lineFrequencies[lineFill++] =
          (float)(demod.Process(af[i]) - offsetHz);
        if (lineFill < expected) continue;

        UpdateLineSyncOffset(lineFrequencies, expected);
        float[] line = lineFrequencies.AsSpan(0, expected).ToArray();
        if (profile.Native != null) nativeRenderer.Render(picture!, profile, lineIndex, line);
        else SstvOfflineRasterDecoder.RenderLine(picture!, profile, lineIndex, line);

        lineIndex++;
        lineFill = 0;
        int total = activeTiming.Lines;
        bool done = lineIndex >= total;
        if (done || lineIndex % 12 == 0)
        {
          Bitmap frame = new Bitmap(picture!);
          try { ImageReady?.Invoke(frame, profile.Name, done, -offsetHz); }
          catch { frame.Dispose(); throw; }
          if (ImageReady == null) frame.Dispose();
        }
        if (done) Reset();
      }
    }

    private void UpdateLineSyncOffset(float[] frequencies, int samples)
    {
      if (profile == null || !AutoFrequencyCorrection) return;
      double syncHz = activeTiming.SyncHz, syncAtMs = activeTiming.SyncAtMs, syncMs = activeTiming.SyncMs;
      if (syncMs < 4) return;
      int first = Math.Clamp((int)((syncAtMs + 1.4) * 48), 0, samples);
      int last = Math.Clamp((int)((syncAtMs + syncMs - 1.0) * 48), first, samples);
      if (last - first < 90) return;
      double sum = 0, squares = 0;
      for (int i = first; i < last; i++)
      {
        double v = frequencies[i];
        sum += v;
        squares += v * v;
      }
      int count = last - first;
      double mean = sum / count;
      double sigma = Math.Sqrt(Math.Max(0, squares / count - mean * mean));
      if (sigma < 50 && Math.Abs(mean - syncHz) < 95)
        offsetHz = Math.Clamp(offsetHz + .22 * (mean - syncHz), -400, 400);
    }

    public void Reset()
    {
      picture?.Dispose();
      picture = null;
      profile = null;
      armedMode = null;
      manualSync = null;
      nativeRenderer = new();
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
