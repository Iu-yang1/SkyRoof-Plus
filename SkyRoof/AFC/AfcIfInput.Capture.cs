using System;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using VE3NEA;

namespace SkyRoof.AFC
{
  public sealed partial class AfcIfInput
  {
    private void OnSamples(object? sender, DataEventArgs<float> e)
    {
      try
      {
        if (disposed || e.Count <= 0) return;
        float[]? pcm = null, displayPcm = null;
        long gen = 0, endSample = 0;
        DateTime packetUtc;
        AfcSignalMode selected = default;
        AfcAcquisitionPreset preset = AfcAcquisitionPreset.Adaptive;
        bool refPresent = false, preserveLegacy = false;
        double expected = 0, predictedIf = double.NaN, coordinate=double.NaN;
        AfcSignalProcessing analyzer;
        int spectrumAxis=0;
        lock (sync)
        {
          if (disposed) return;
          int accepted = Math.Min(e.Count, e.Data.Length);
          packetUtc = NormalizePacketUtc(e.Utc, lastUtc, lastSourceUtc,
            accepted, out bool discontinuity);
          if (discontinuity)
          {
            generation++;
            buffer.Clear();
            lastResultUtc = default;
            latestObservation = null;
            scheduledAnalyses = completedAnalyses = failedAnalyses = 0;
            lastAnalysisMs = 0;
          }
          lastUtc = packetUtc;
          lastSourceUtc = e.Utc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(e.Utc, DateTimeKind.Utc) :
            e.Utc.ToUniversalTime();
          totalSamples += accepted;
          buffer.Append(e.Data.AsSpan(0,accepted));
          if (mode == AfcSignalMode.FT4)
            ft4Identity.TrySchedule(generation,packetUtc,used,captureReferenceHz,CopyRingWindow);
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
            { predictedIf = trackingHint; coordinate=receiverCoordinate; spectrumAxis=trackingAxis; }
          }
          analyzer = processor;
        }
        if(displayPcm!=null) DispatchDisplay(displayPcm,packetUtc,gen);
        if(pcm!=null) DispatchMeasurement(pcm,packetUtc,new AnalysisRequest(analyzer,selected,gen,
          expected,refPresent,preset,preserveLegacy,endSample,predictedIf,coordinate,spectrumAxis));
      }
      catch (Exception ex)
      {
        Interlocked.Exchange(ref busy, 0);
        Interlocked.Exchange(ref displayBusy, 0);
        Log.Warning(ex, "AFC IF capture failed");
      }
    }

    private readonly record struct AnalysisRequest(AfcSignalProcessing Analyzer,AfcSignalMode Mode,
      long Generation,double ExpectedHz,bool Pilot,AfcAcquisitionPreset Preset,bool Legacy,
      long EndSample,double PredictionHz,double ReceiverCoordinateHz,int SpectrumAxis);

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
            if(request.Mode==AfcSignalMode.FT4)request.Analyzer.SetFt4SpectrumAxis(request.SpectrumAxis);
            if(request.Mode==AfcSignalMode.FT4 && ft4Identity.Latest(version,packetUtc) is { } identity)
              request.Analyzer.ConfirmFt4Identity(identity.Generation,identity.TrackId,identity.Axis,identity.SlotUtc);
            AfcObservation obs = request.Analyzer.Analyze(data, request.Mode, analysisUtc,
              version, request.ExpectedHz, request.Pilot, request.Preset, request.Legacy, request.EndSample, request.PredictionHz,request.ReceiverCoordinateHz);
            lock (sync)
            {
              if (disposed || version != generation) return;
              completedAnalyses++;
              lastResultUtc = obs.SampleUtc;
              latestObservation = obs;
              if (request.Mode == AfcSignalMode.FT4) ft4Identity.Observe(obs);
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

    private float[] CopyRingWindow(int tail,int count) => buffer.Copy(tail,count);

  }
}
