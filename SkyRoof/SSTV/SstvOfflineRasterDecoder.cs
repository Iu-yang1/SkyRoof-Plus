using System;
using System.Drawing;
using System.IO;
using NAudio.Wave;
using VE3NEA.SkySSTV;

namespace SkyRoof.SSTV
{
  /// <summary>
  /// A continuously clocked analytic FM-subcarrier discriminator. A triple
  /// complex low-pass after 1900-Hz downmix removes the 3800-Hz real-signal
  /// image while retaining the SSTV 1500–2300-Hz instantaneous frequency.
  /// This path is distinct from the rig's RF/IF CAT calibration.
  /// </summary>
  // Filter and calibration are applied to video only; sync retains its established discriminator.
  public readonly record struct SstvRxRasterOptions(int FilterPreset, int BlackOffsetHz = 0, int WhiteOffsetHz = 0)
  {
    public void Validate()
    {
      if (FilterPreset is < 0 or > 2 || BlackOffsetHz is < -100 or > 100 || WhiteOffsetHz is < -100 or > 100)
        throw new ArgumentOutOfRangeException(nameof(FilterPreset), "SSTV filter or video calibration outside supported range.");
    }

    internal double Alpha => FilterPreset switch { 1 => .18, 2 => .085, _ => .12 };
    internal int PhaseLag => FilterPreset == 2 ? 4 : 1;
    // Relative low-frequency group delay, preserving the original sampling phase at preset 0.
    internal double PixelDelayMs => Math.Max(0, .4 + (3 * ((1 - Alpha) / Alpha - (1 - .12) / .12) + (PhaseLag - 1) / 2.0 + 3) / 48);
    internal double Level(double hz, bool narrow)
    {
      double black = (narrow ? 2044 : SstvTones.Black) + BlackOffsetHz;
      double white = (narrow ? 2300 : SstvTones.Black + SstvTones.Span) + WhiteOffsetHz;
      return Math.Clamp((hz - black) * 255 / (white - black), 0, 255);
    }
  }

  public sealed class SstvAfToneDiscriminator
  {
    private const double Fs = 48000;
    private readonly double alpha;
    private readonly double[] historyI, historyQ;
    private int historyIndex;
    // A six-sample delayed average has a null at the 4 kHz downmix image.
    // Keep it out of the sync path; only video needs the extra 3-sample delay.
    private readonly double[]? imageI, imageQ;
    private int imageIndex;

    public SstvAfToneDiscriminator(SstvRxRasterOptions options = default, bool video = false)
    {
      options.Validate();
      alpha = options.Alpha;
      historyI = new double[options.PhaseLag];
      historyQ = new double[options.PhaseLag];
      if (video) { imageI = new double[6]; imageQ = new double[6]; }
    }
    private const double Omega = 2 * Math.PI * 1900 / Fs;
    private static readonly double StepCos = Math.Cos(Omega);
    private static readonly double StepSin = Math.Sin(Omega);
    private double oscCos = 1, oscSin;
    private double aI, aQ, bI, bQ, cI, cQ;
    private int count;
    public bool HasTone { get; private set; }

    public double Process(float sample)
    {
      double real = 2 * sample * oscCos;
      double imag = -2 * sample * oscSin;
      double cosine = oscCos * StepCos - oscSin * StepSin;
      double sine = oscCos * StepSin + oscSin * StepCos;
      oscCos = cosine;
      oscSin = sine;
      if (++count % 48000 == 0)
      {
        double norm = Math.Sqrt(oscCos * oscCos + oscSin * oscSin);
        oscCos /= norm;
        oscSin /= norm;
      }
      aI += alpha * (real - aI);
      aQ += alpha * (imag - aQ);
      bI += alpha * (aI - bI);
      bQ += alpha * (aQ - bQ);
      cI += alpha * (bI - cI);
      cQ += alpha * (bQ - cQ);

      double i = cI, q = cQ;
      if (imageI is not null && imageQ is not null)
      {
        i = (cI + imageI[imageIndex]) * .5;
        q = (cQ + imageQ[imageIndex]) * .5;
        imageI[imageIndex] = cI;
        imageQ[imageIndex] = cQ;
        if (++imageIndex == imageI.Length) imageIndex = 0;
      }
      double lastI = historyI[historyIndex], lastQ = historyQ[historyIndex];
      double phaseDelta = Math.Atan2(q * lastI - i * lastQ,
        i * lastI + q * lastQ);
      historyI[historyIndex] = i;
      historyQ[historyIndex] = q;
      if (++historyIndex == historyI.Length) historyIndex = 0;
      double hz = 1900 + phaseDelta * Fs / (2 * Math.PI * historyI.Length);
      // The neutral frequency fallback is not a measured 1900-Hz carrier.
      HasTone = count > 128 && double.IsFinite(hz) && hz is >= 650 and <= 3000 &&
        cI * cI + cQ * cQ > 1e-8;
      return HasTone ? hz : 1900;
    }
  }

  /// <summary>
  /// Manual-mode recorded-wave raster receiver for the extended MMSSTV
  /// families. It reads only one row of audio at a time rather than
  /// allocating an entire 7-minute demodulated PCM buffer. This method
  /// assumes the selected mode and that the WAV starts at the VIS leader;
  /// live VIS acquisition and slant calibration remain separate tasks.
  /// </summary>
  public readonly record struct SstvRasterReplayOptions(bool Headerless, double PhaseMs, System.Threading.CancellationToken CancellationToken = default, SstvRxRasterOptions Raster = default);

  public static class SstvOfflineRasterDecoder
  {
    public static Bitmap Decode(string wavPath, SstvTxModeProfile profile,
      TimeSpan leadingAudio = default, double pitchCorrectionHz = 0,
      double sampleClockPpm = 0, SstvRasterReplayOptions options = default)
    {
      ArgumentNullException.ThrowIfNull(profile);
      using var wave = new WaveFileReader(wavPath);
      if (wave.WaveFormat.SampleRate != 48000 ||
          wave.WaveFormat.Channels != 1 ||
          wave.WaveFormat.BitsPerSample != 16)
        throw new InvalidDataException("接收录音必须为 48 kHz / 16-bit / 单声道 WAV。");

      var timing = SstvRasterTiming.For(profile);
      double header = SstvRasterTiming.HeaderMs(profile);
      if (options.Headerless) header = 0;
      double lineMs = timing.LineMs;
      int lines = timing.Lines;
      if (leadingAudio < TimeSpan.Zero || leadingAudio.TotalSeconds > 120 ||
          !double.IsFinite(pitchCorrectionHz) || Math.Abs(pitchCorrectionHz) > 2000)
        throw new ArgumentOutOfRangeException(nameof(pitchCorrectionHz));
      if (!double.IsFinite(sampleClockPpm) ||
          Math.Abs(sampleClockPpm) > 1000)
        throw new ArgumentOutOfRangeException(nameof(sampleClockPpm),
          "SSTV sample-clock adjustment must be within ±1000 ppm.");
      double scale = 1 + sampleClockPpm / 1_000_000.0;
      if (!double.IsFinite(options.PhaseMs)) throw new ArgumentOutOfRangeException(nameof(options));
      double leadingMs = leadingAudio.TotalMilliseconds + options.PhaseMs;
      if (leadingMs + header * scale < 0) throw new ArgumentOutOfRangeException(nameof(options.PhaseMs));
      double expected = (leadingMs + (header + lines * lineMs) * scale) / 1000;
      if (wave.TotalTime.TotalSeconds + .02 < expected)
        throw new InvalidDataException(
          "录音时长不足以解码所选 SSTV 模式的完整图像。");

      int discarded = checked((int)Math.Round((leadingMs + header * scale) * 48) * 2);
      byte[] skip = new byte[8192];
      while (discarded > 0)
      {
        int read = wave.Read(skip, 0, Math.Min(skip.Length, discarded));
        if (read <= 0) throw new EndOfStreamException("SSTV header truncated.");
        discarded -= read;
      }
      var demod = new SstvAfToneDiscriminator(options.Raster, video: true);
      var picture = new Bitmap(profile.Width, profile.Height);
      var nativeRenderer = new SstvNativeRasterRenderer();
      try
      {
        long previous = (long)Math.Round((leadingMs + header * scale) * 48);
        for (int line = 0; line < lines; line++)
        {
          options.CancellationToken.ThrowIfCancellationRequested();
          long next = (long)Math.Round(
            (leadingMs + (header + (line + 1) * lineMs) * scale) * 48);
          int samples = checked((int)(next - previous));
          previous = next;
          byte[] bytes = new byte[samples * 2];
          int offset = 0;
          while (offset < bytes.Length)
          {
            int got = wave.Read(bytes, offset, bytes.Length - offset);
            if (got <= 0) throw new EndOfStreamException("SSTV raster truncated.");
            offset += got;
          }
          var hz = new float[samples];
          for (int n = 0; n < samples; n++)
          {
            short pcm = (short)(bytes[2 * n] | bytes[2 * n + 1] << 8);
            hz[n] = (float)(demod.Process(pcm / 32768f) - pitchCorrectionHz);
          }

          if (Math.Abs(sampleClockPpm) > .001)
          {
            int nominal = (int)(Math.Round((line + 1) * lineMs * 48) -
              Math.Round(line * lineMs * 48));
            hz = ResampleFrequencyLine(hz, nominal);
          }
          if (profile.Native != null) nativeRenderer.Render(picture, profile, line, hz, options.Raster);
          else RenderLine(picture, profile, line, hz, options.Raster);
        }
        return picture;
      }
      catch
      {
        picture.Dispose();
        throw;
      }
    }

    /// <summary>
    /// Reproject one measured raster line onto the nominal mode clock.
    /// Resampling instantaneous frequency (not raw audio) preserves the
    /// SSTV pixel tone scale and avoids extrapolation at the line edge.
    /// </summary>
    internal static float[] ResampleFrequencyLine(ReadOnlySpan<float> source,
      int targetSamples)
    {
      if (source.Length < 2 || targetSamples < 2 || targetSamples > 150000)
        throw new ArgumentOutOfRangeException(nameof(targetSamples));
      var output = new float[targetSamples];
      double ratio = (double)source.Length / targetSamples;
      for (int n = 0; n < targetSamples; n++)
      {
        double sourceIndex = Math.Clamp((n + .5) * ratio - .5,
          0, source.Length - 1);
        int left = (int)sourceIndex;
        int right = Math.Min(left + 1, source.Length - 1);
        double fractional = sourceIndex - left;
        output[n] = (float)((1 - fractional) * source[left] +
          fractional * source[right]);
      }
      return output;
    }

    internal static void RenderLine(Bitmap picture,
      SstvTxModeProfile profile, int line, float[] hz, SstvRxRasterOptions options = default)
    {
      int rowsPerScan = profile.Extra?.RowsPerScan ?? 1;
              int width = profile.Width;
              double[] red, green, blue;
              double[]? nextY = null;
              bool chroma = false;
              if (profile.Rgb is { } rgbLine)
              {
                (red, green, blue) = DecodeRgbLine(hz, rgbLine, width, options);
              }
              else
              {
                var spec = profile.Extra!;
                (red, green, blue, nextY, chroma) = DecodeExtraLine(hz, spec, width, options);
              }
              int row = line * rowsPerScan;
              for (int x = 0; x < width; x++)
              {
                if (chroma)
                {
                  var (r, g, b) = YCrCb.ToRgb(red[x], green[x], blue[x]);
                  picture.SetPixel(x, row, Color.FromArgb(Round(r), Round(g), Round(b)));
                  if (rowsPerScan == 2 && row + 1 < profile.Height)
                  {
                    (r, g, b) = YCrCb.ToRgb(nextY?[x] ?? red[x], green[x], blue[x]);
                    picture.SetPixel(x, row + 1, Color.FromArgb(Round(r), Round(g), Round(b)));
                  }
                }
                else
                {
                  var pixel = Color.FromArgb(Round(red[x]), Round(green[x]), Round(blue[x]));
                  picture.SetPixel(x, row, pixel);
                  if (rowsPerScan == 2 && row + 1 < profile.Height)
                    picture.SetPixel(x, row + 1, pixel);
                }
              }
    }

    private static (double[] r, double[] g, double[] b)
      DecodeRgbLine(float[] hz, SstvRgbTxSpec spec, int width, SstvRxRasterOptions options)
    {
      double at = 0;
      double[] r, g, b;
      if (spec.Layout == SstvRgbTxLayout.Scottie)
      {
        at += 1.5;
        g = Scan(hz, at, spec.ScanMs, width, options: options); at += spec.ScanMs + 1.5;
        b = Scan(hz, at, spec.ScanMs, width, options: options); at += spec.ScanMs + 9 + 1.5;
        r = Scan(hz, at, spec.ScanMs, width, options: options);
      }
      else if (spec.Layout == SstvRgbTxLayout.Martin)
      {
        at = spec.SyncMs + spec.PorchMs;
        g = Scan(hz, at, spec.ScanMs, width, options: options); at += spec.ScanMs + spec.PorchMs;
        b = Scan(hz, at, spec.ScanMs, width, options: options); at += spec.ScanMs + spec.PorchMs;
        r = Scan(hz, at, spec.ScanMs, width, options: options);
      }
      else
      {
        at = spec.SyncMs + spec.PorchMs;
        r = Scan(hz, at, spec.ScanMs, width, options: options); at += spec.ScanMs;
        g = Scan(hz, at, spec.ScanMs, width, options: options); at += spec.ScanMs;
        b = Scan(hz, at, spec.ScanMs, width, options: options);
      }
      return (r, g, b);
    }

    private static (double[] r, double[] g, double[] b, double[]? y2, bool chroma)
      DecodeExtraLine(float[] hz, SstvExtraTxSpec mode, int width, SstvRxRasterOptions options)
    {
      double at = mode.SyncMs + mode.PorchMs;
      double[] r, g, b;
      switch (mode.Layout)
      {
        case SstvExtraLayout.P:
          r = Scan(hz, at, mode.ScanMs, width, options: options); at += mode.ScanMs + mode.PorchMs;
          g = Scan(hz, at, mode.ScanMs, width, options: options); at += mode.ScanMs + mode.PorchMs;
          b = Scan(hz, at, mode.ScanMs, width, options: options);
          return (r, g, b, null, false);

        case SstvExtraLayout.Mp:
        case SstvExtraLayout.NarrowMp:
          bool narrow = mode.Narrow;
          r = Scan(hz, at, mode.ScanMs, width, narrow, options: options); at += mode.ScanMs;
          g = Scan(hz, at, mode.ScanMs, width, narrow, options: options); at += mode.ScanMs;
          b = Scan(hz, at, mode.ScanMs, width, narrow, options: options); at += mode.ScanMs;
          return (r, g, b, Scan(hz, at, mode.ScanMs, width, narrow, options: options), true);

        case SstvExtraLayout.Mr:
          r = Scan(hz, at, mode.ScanMs, width, options: options); at += mode.ScanMs + .1;
          g = Scan(hz, at, mode.ScanMs / 2, width, options: options); at += mode.ScanMs / 2 + .1;
          b = Scan(hz, at, mode.ScanMs / 2, width, options: options);
          return (r, g, b, null, true);

        case SstvExtraLayout.Robot24:
          r = Scan(hz, at, mode.ScanMs, width, options: options); at += mode.ScanMs + 4;
          g = Scan(hz, at, mode.ScanMs / 2, width, options: options); at += mode.ScanMs / 2 + 4;
          b = Scan(hz, at, mode.ScanMs / 2, width, options: options);
          return (r, g, b, null, true);

        case SstvExtraLayout.RobotBw:
          r = Scan(hz, at, mode.ScanMs, width, options: options);
          return (r, r, r, null, false);

        case SstvExtraLayout.NarrowMc:
          r = Scan(hz, at, mode.ScanMs, width, true, options: options); at += mode.ScanMs;
          g = Scan(hz, at, mode.ScanMs, width, true, options: options); at += mode.ScanMs;
          b = Scan(hz, at, mode.ScanMs, width, true, options: options);
          return (r, g, b, null, false);

        case SstvExtraLayout.Avt:
          r = Scan(hz, 0, mode.ScanMs, width, options: options);
          g = Scan(hz, mode.ScanMs, mode.ScanMs, width, options: options);
          b = Scan(hz, 2 * mode.ScanMs, mode.ScanMs, width, options: options);
          return (r, g, b, null, false);

        default: throw new NotSupportedException(mode.Layout.ToString());
      }
    }

    internal static double[] Scan(float[] frequencies,
      double atMs, double durationMs, int pixels, bool narrow = false, SstvRxRasterOptions options = default)
    {
      double[] values = new double[pixels];
      double pixelMs = durationMs / pixels;
      for (int x = 0; x < pixels; x++)
      {
        // Narrow the integration window to reduce transitions' influence.
        // The analytic IIR path adds approximately half a millisecond.
        double beginMs = atMs + (x + .22) * pixelMs + options.PixelDelayMs;
        double endMs = atMs + (x + .78) * pixelMs + options.PixelDelayMs;
        int start = Math.Clamp((int)Math.Round(beginMs * 48), 0, frequencies.Length - 1);
        int end = Math.Clamp((int)Math.Round(endMs * 48), start + 1, frequencies.Length);
        double mean = 0;
        for (int i = start; i < end; i++) mean += frequencies[i];
        mean /= end - start;
        values[x] = options.Level(mean, narrow);
      }
      return values;
    }

    private static int Round(double value) => Math.Clamp(
      (int)Math.Round(value), 0, 255);
  }
}
