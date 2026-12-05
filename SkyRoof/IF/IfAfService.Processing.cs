using System;
using System.Buffers;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Serilog;
using VE3NEA;
using SkyRoof.AFC;

namespace SkyRoof.IF
{
  public sealed partial class IfAfService
  {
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
          ProcessFrame(frame,dsp,leveler,mode);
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

    private void ProcessFrame(Frame frame,IfAfDemodulator dsp,IfAfAudioLeveler leveler,IfAfMode mode)
    {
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
}
