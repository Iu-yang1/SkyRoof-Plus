using System;
using System.Drawing;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MathNet.Numerics;
using Serilog;
using VE3NEA.SkySSTV;

namespace SkyRoof.SSTV;

public sealed partial class SstvAudioReceiveSession
{
    private async Task RunAsync(ChannelReader<AudioBlock> reader, CancellationToken token,
        SstvReceiveSource source, int version, SstvIfModulation ifModulation)
    {
        var recording = new SstvRxAudioBuffer();
        lock (gate)
        {
            if (version != epoch) return;
            Volatile.Write(ref rxAudio, recording);
        }
        using var pipeline = new ReceivePipeline(this, recording, source, version, ifModulation);
        try
        {
            await foreach (var block in reader.ReadAllAsync(token))
            {
                if (Volatile.Read(ref epoch) != version) return;
                pipeline.Process(block);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Log.Error(ex, "SSTV AF/IF receiver stopped unexpectedly"); }
    }

    // Each pipeline owns exactly one decoder generation. All DSP and reset
    // operations run on the same worker; UI callbacks only publish snapshots.
    private sealed partial class ReceivePipeline : IDisposable
    {
        private readonly SstvAudioReceiveSession owner;
        private readonly int version;
        private readonly SstvIfModulation? ifMode;
        private readonly SstvRxAudioBuffer recording;
        private readonly SstvIfAudioDemodulator ifDemod;
        private readonly SstvLiveRasterReceiver raster = new();
        private readonly SstvAfFrequencyShifter manualShifter = new();
        private readonly SstvAfFrequencyShifter shifter = new();
        private readonly SstvNativeLineSyncAfc nativeSync = new();
        private readonly SstvLiveFskIdDetector liveFsk = new();
        private readonly SstvVisAfcDetector visDetector = new();
        private readonly SstvReceiveSpectrum spectrum = new();
        private SstvDecoder decoder = new();
        private int nativeCorrection, previousManual;
        private bool previousAuto;
        private double fmPhase;
        private long lastDropped, observedSamples;
        private string observationSession = Guid.NewGuid().ToString("N");

        internal ReceivePipeline(SstvAudioReceiveSession owner, SstvRxAudioBuffer recording,
            SstvReceiveSource source, int version, SstvIfModulation modulation)
        {
            this.owner = owner;
            this.recording = recording;
            this.version = version;
            ifMode = source is SstvReceiveSource.Capture12kIf or SstvReceiveSource.Loopback12kIf
                ? modulation : null;
            ifDemod = new(modulation);
            previousManual = owner.ManualCorrectionHz;
            previousAuto = owner.AutoVisEnabled;
            raster.FrameStarted += recording.Mark;
            raster.ReceiveStateChanged += OnReceiveState;
            raster.SyncObserved += OnSync;
            raster.ImageReady += OnRasterImage;
            nativeSync.OffsetUpdated += OnNativeOffset;
            liveFsk.StationIdentified += OnStationIdentified;
            visDetector.Reset(version);
            visDetector.VisLocked += OnVis;
            AttachDecoder();
        }

        internal void Process(AudioBlock block)
        {
            long droppedNow = owner.DroppedBlocks;
            if (block.Discontinuity || droppedNow != lastDropped)
            {
                lastDropped = droppedNow;
                ResetAfterGap();
            }
            int manualHz = owner.ManualCorrectionHz;
            bool automatic = owner.AutoVisEnabled;
            ApplyControls(manualHz, automatic);
            var af = new float[block.Samples.Length];
            PrepareReceiveAudio(block.Samples, af, ifMode.HasValue ? ifDemod : null, recording, manualShifter, manualHz);
            spectrum.Push(af, OnSpectrum);
            visDetector.Process(af);
            nativeSync.Process(af);
            liveFsk.Process(af);
            var forced = Interlocked.Exchange(ref owner.manuallyRequestedMode, null);
            if (forced != null) raster.ArmMode(forced);
            int correction = automatic ? nativeCorrection : 0;
            raster.Process(af);
            observedSamples += af.Length;
            owner.UpdateFrequencyObservation(raster, new(block.EndUtc, observedSamples, observationSession,
                manualHz, version, ifMode));
            Volatile.Write(ref owner.autoVisCorrectionHz, automatic
                ? raster.IsDecoding ? (int)Math.Round(raster.CorrectionHz) : correction : 0);
            ProcessNative(af, correction);
        }

        private void ApplyControls(int manualHz, bool automatic)
        {
            owner.ApplyRasterControls(raster, automatic);
            if (!automatic && previousAuto)
            {
                nativeCorrection = 0;
                nativeSync.Disable();
            }
            if (manualHz != previousManual)
            {
                int delta = manualHz - previousManual;
                raster.ShiftReference(delta);
                if (automatic && nativeSync.Active)
                {
                    nativeSync.ShiftReference(delta);
                    nativeCorrection = Math.Clamp(nativeCorrection - delta, -500, 500);
                }
                previousManual = manualHz;
            }
            previousAuto = automatic;
        }

        private void ResetAfterGap()
        {
            // Never splice disconnected PCM into a plausible-looking scan.
            DetachDecoder();
            decoder.Dispose();
            decoder = new SstvDecoder();
            AttachDecoder();
            ifDemod.Reset();
            manualShifter.Reset();
            shifter.Reset();
            raster.ResetStream();
            observedSamples = 0;
            observationSession = Guid.NewGuid().ToString("N");
            Volatile.Write(ref owner.latestFrequencyObservation, null);
            recording.Reset();
            nativeSync.Reset();
            liveFsk.Reset();
            visDetector.Reset(version);
            Volatile.Write(ref owner.autoVisCorrectionHz, 0);
            nativeCorrection = 0;
            fmPhase = 0;
            spectrum.Reset();
        }

        private void ProcessNative(float[] af, int correction)
        {
            var iq = new Complex32[af.Length];
            int i = 0;
            foreach (float sample in af)
            {
                double audio = shifter.Process(sample, correction);
                fmPhase += 2.0 * Math.PI * (FmDeviationHz / SampleRate) * audio;
                if (fmPhase > Math.PI) fmPhase -= 2 * Math.PI;
                if (fmPhase < -Math.PI) fmPhase += 2 * Math.PI;
                iq[i++] = new Complex32((float)Math.Cos(fmPhase), (float)Math.Sin(fmPhase));
            }
            decoder.Process(iq);
        }

        private void AttachDecoder()
        {
            decoder.ImageUpdated += OnImage;
            decoder.ImageCompleted += OnImage;
        }

        private void DetachDecoder()
        {
            decoder.ImageUpdated -= OnImage;
            decoder.ImageCompleted -= OnImage;
        }

        public void Dispose()
        {
            DetachDecoder();
            decoder.Dispose();
            raster.Dispose();
        }
    }
}
