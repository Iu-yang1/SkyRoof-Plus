using System;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using VE3NEA;
using SkyRoof.IF;

namespace SkyRoof.AFC
{
  public sealed partial class AfcIfInput
  {
    private void OnSamples(object? sender, DataEventArgs<float> e)
      => AcceptSamples(e.Data.AsSpan(0,Math.Clamp(e.Count,0,e.Data.Length)),e.Utc);

    private void OnSharedFrame(RawIfPcmFrame frame)
      => AcceptSamples(frame.Samples,frame.Utc,frame.Discontinuity,frame.FirstSampleIndex,frame.HardwareTimestamp);

    private void AcceptSamples(ReadOnlySpan<float> samples,DateTime sourceUtc,
      bool sourceDiscontinuity=false,long firstSampleIndex=-1,bool hardwareTimestamp=false)
    {
      try
      {
        if (disposed || samples.IsEmpty) return;
        float[]? pcm = null, displayPcm = null;
        long gen = 0, endSample = 0;
        DateTime packetUtc;
        AfcSignalMode selected = default;
        AfcAcquisitionPreset preset = AfcAcquisitionPreset.Adaptive;
        bool refPresent = false, preserveLegacy = false;
        double expected = 0, predictedIf = double.NaN, coordinate=double.NaN;
        AfcSignalProcessing analyzer;
        AfcTrackingHintTimeline? sampledTimeline=null;
        lock (sync)
        {
          if (disposed) return;
          packetUtc=AppendPacket(samples,sourceUtc,sourceDiscontinuity,firstSampleIndex,hardwareTimestamp);
          long tick = Environment.TickCount64;
          gen = generation;
          if (displayEnabled && used >= AfcIfDisplayAnalyzer.FftSize &&
              tick - lastDisplayMs >= 65 &&
              Interlocked.CompareExchange(ref displayBusy, 1, 0) == 0)
          {
            lastDisplayMs = tick;
            int n = AfcIfDisplayAnalyzer.FftSize;
            displayPcm = buffer.Copy(0,n);
          }
          // Mode-specific short bursts. Never analyze 2 seconds of stale
          // FM when a 400-ms SO-50 voice transmission is all we have.
          // CW and piloted SSB have dedicated (slightly longer) windows.
          var profile = AfcTrackingProfile.For(mode, pilot,
            (AfcAcquisitionPreset)acquisitionPreset, legacyTone);
          if (used >= profile.MinimumSamples &&
              tick - lastAnalysisMs >= profile.CadenceMilliseconds &&
              Interlocked.CompareExchange(ref busy, 1, 0) == 0)
          {
            lastAnalysisMs = tick;
            scheduledAnalyses++;
            endSample = totalSamples;
            int n = Math.Min(used, profile.WindowSamples);
            pcm = buffer.Copy(0,n);
            selected = mode;
            preset = (AfcAcquisitionPreset)acquisitionPreset;
            refPresent = pilot;
            preserveLegacy = legacyTone;
            expected = targetOffset;
            if (!preserveLegacy && trackingHintGeneration == generation)
            {
              var hint=trackingHints.At(packetUtc);
              predictedIf=hint.PredictedIfHz;coordinate=hint.ReceiverCoordinateHz;
              sampledTimeline=trackingHints;
            }
          }
          analyzer = processor;
        }
        if(displayPcm!=null) DispatchDisplay(displayPcm,packetUtc,gen);
        if(pcm!=null) DispatchMeasurement(pcm,packetUtc,new AnalysisRequest(analyzer,selected,gen,
          expected,refPresent,preset,preserveLegacy,endSample,predictedIf,coordinate,sampledTimeline));
      }
      catch (Exception ex)
      {
        Interlocked.Exchange(ref busy, 0);
        Interlocked.Exchange(ref displayBusy, 0);
        Log.Warning(ex, "AFC IF capture failed");
      }
    }

    // Caller holds sync; a discontinuity starts a fresh analysis generation.
    private DateTime AppendPacket(ReadOnlySpan<float> samples,DateTime sourceUtc,
      bool sourceDiscontinuity,long firstSampleIndex,bool hardwareTimestamp)
    {
      int accepted = samples.Length;
      bool sourceGap = sourceDiscontinuity ||
        !AfcPcmRing.FramesContinuous(sharedNextSample,firstSampleIndex);
      bool discontinuity=false;
      DateTime packetUtc=hardwareTimestamp?sourceUtc:NormalizePacketUtc(sourceUtc,sourceGap?default:lastUtc,
        sourceGap?default:lastSourceUtc,accepted,out discontinuity);
      if (sourceGap || discontinuity)
      {
        generation++;
        buffer.Clear();
        lastResultUtc = default;
        latestObservation = null;
        scheduledAnalyses = completedAnalyses = failedAnalyses = 0;
        lastAnalysisMs = 0;
      }
      lastUtc = packetUtc;
      lastSourceUtc = sourceUtc.Kind == DateTimeKind.Unspecified
        ? DateTime.SpecifyKind(sourceUtc, DateTimeKind.Utc) :
        sourceUtc.ToUniversalTime();
      sharedNextSample = firstSampleIndex>=0?firstSampleIndex+accepted:-1;
      totalSamples += accepted;
      buffer.Append(samples);
      return packetUtc;
    }

    private readonly record struct AnalysisRequest(AfcSignalProcessing Analyzer,AfcSignalMode Mode,
      long Generation,double ExpectedHz,bool Pilot,AfcAcquisitionPreset Preset,bool Legacy,
      long EndSample,double PredictionHz,double ReceiverCoordinateHz,AfcTrackingHintTimeline? TrackingTimeline);

    private void DispatchDisplay(float[] displayPcm,DateTime packetUtc,long gen)
    {
          float[] displayData = displayPcm;
          _ = Task.Run(() =>
          {
            try
            {
              AfcIfDisplayFrame frame;
              lock (displayGate)
                frame = displayAnalyzer.Analyze(displayData, packetUtc, gen);
              lock (sync)
                if (disposed || gen != generation || !displayEnabled) return;
              DisplayFrameAvailable?.Invoke(frame);
            }
            catch (Exception ex)
            {
              if (!disposed) Log.Warning(ex, "AFC display-only IF FFT failed");
            }
            finally { Interlocked.Exchange(ref displayBusy, 0); }
          });
    }

    private void DispatchMeasurement(float[] pcm,DateTime packetUtc,AnalysisRequest request)
    {
        float[] data = pcm;
        long version = request.Generation;
        _ = Task.Run(() =>
        {
          try
          {
            // Timestamp the physical center of this actual short window.
            // Different modes do NOT share a fictitious 2-second lag.
            double centerLagSeconds = data.Length / 48000.0 / 2.0;
            DateTime analysisUtc = packetUtc.AddSeconds(-centerLagSeconds);
            AfcObservation obs = request.Analyzer.Analyze(data, request.Mode, analysisUtc,
              version, request.ExpectedHz, request.Pilot, request.Preset, request.Legacy, request.EndSample, request.PredictionHz,request.ReceiverCoordinateHz,request.TrackingTimeline);
            lock (sync)
            {
              if (disposed || version != generation) return;
              completedAnalyses++;
              lastResultUtc = obs.SampleUtc;
              latestObservation = obs;
            }
            ObservationAvailable?.Invoke(obs);
          }
          catch (Exception ex)
          {
            lock (sync) failedAnalyses++;
            if (!disposed) Log.Warning(ex, "AFC IF DSP failed");
          }
          finally { Interlocked.Exchange(ref busy, 0); }
        });
    }


  }
}
