using Grpc.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using SkyRoof.AFC;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Station;

public sealed class StationAfcCaptureWorker : BackgroundService
{
    private readonly TrackingJobRunner runner;
    private readonly ILogger<StationAfcCaptureWorker> logger;

    public StationAfcCaptureWorker(TrackingJobRunner runner, ILogger<StationAfcCaptureWorker> logger)
    {
        this.runner = runner;
        this.logger = logger;
    }

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object stateGate = new();
    private AfcCaptureStatus state = new() { Detail = "Idle" };
    private CancellationTokenSource? capture;
    private Task? worker;
    private AfcCaptureTarget? pending;
    internal AfcCaptureStatus Snapshot() { lock (stateGate) return state.Clone(); }

    private static AfcAcquisitionPreset Validate(AfcCaptureTarget target)
    {
        if (!double.IsFinite(target.TargetHz) || Math.Abs(target.TargetHz) > 6000 ||
            (target.HasCenterHz && (!double.IsFinite(target.CenterHz) || Math.Abs(target.CenterHz) > 6000)) ||
            !Enum.TryParse<AfcAcquisitionPreset>(target.Preset, true, out var preset) || !Enum.IsDefined(preset))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid IF target or acquisition preset."));
        return preset;
    }

    internal async Task<AfcCaptureStatus> BeginAsync(AfcCaptureStart request, CancellationToken token)
    {
        if (request.Control is null || request.Target is null)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "AFC profile and IF target required."));
        Validate(request.Target);
        string? endpoint = Environment.GetEnvironmentVariable("SKYROOF_AFC_IF_DEVICE");
        if (string.IsNullOrWhiteSpace(endpoint))
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "Configure the station's actual 12 kHz IF endpoint (SKYROOF_AFC_IF_DEVICE)."));
        await gate.WaitAsync(token);
        try
        {
            if (worker is { IsCompleted: false })
                throw new RpcException(new Status(StatusCode.AlreadyExists, "Station IF capture already running."));
            capture?.Dispose();
            var opened = await runner.OpenAfcAsync(request.Control, token);
            capture = new CancellationTokenSource();
            var ct = capture.Token;
            lock (stateGate) { pending = null; state = new() { Running = true, Detail = "Opening station IF", Afc = opened }; }
            worker = Task.Run(() => CaptureAsync(endpoint, request.Clone(), opened.SessionId, ct), CancellationToken.None);
            return Snapshot();
        }
        finally { gate.Release(); }
    }

    internal AfcCaptureStatus Retarget(AfcCaptureTarget target)
    {
        Validate(target);
        lock (stateGate)
        {
            if (!state.Running) throw new RpcException(new Status(StatusCode.FailedPrecondition, "Station IF capture is not running."));
            pending = target.Clone();
            return state.Clone();
        }
    }

    private async Task CaptureAsync(string endpoint, AfcCaptureStart request, string session, CancellationToken token)
    {
        string detail = "Stopped";
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(endpoint);
            bool loopback = string.Equals(Environment.GetEnvironmentVariable("SKYROOF_AFC_IF_LOOPBACK"), "true", StringComparison.OrdinalIgnoreCase);
            int channel = string.Equals(Environment.GetEnvironmentVariable("SKYROOF_AFC_IF_CHANNEL"), "right", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            using WasapiCapture input = loopback ? new WasapiLoopbackCapture(device) : new WasapiCapture(device);
            if (input.WaveFormat.SampleRate != 48000 || channel >= input.WaveFormat.Channels)
                throw new InvalidDataException("Set station IF endpoint to 48 kHz with the selected channel.");
            var buffer = new StationIfSamples();
            var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            input.DataAvailable += (_, e) =>
            {
                try { buffer.Accept(e.Buffer.AsSpan(0, e.BytesRecorded), input.WaveFormat, channel, DateTime.UtcNow); }
                catch (Exception ex) { stopped.TrySetResult(ex); }
            };
            input.RecordingStopped += (_, e) => stopped.TrySetResult(e.Exception);
            input.StartRecording();
            try { await RunAsync(buffer, request, session, stopped.Task, token); }
            finally { input.StopRecording(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { detail = ex.Message; logger.LogWarning(ex, "Station IF capture ended"); }
        finally
        {
            try
            {
                var closed = await runner.CloseAfcAsync(session, CancellationToken.None);
                lock (stateGate) state.Afc = closed;
            }
            finally
            {
                lock (stateGate) { state.Running = false; state.Detail = detail; state.Spectrum = null; pending = null; }
            }
        }
    }

    private async Task RunAsync(StationIfSamples buffer, AfcCaptureStart request, string session, Task<Exception?> stopped, CancellationToken token)
    {
        var mode = Enum.Parse<AfcSignalMode>(request.Control.Mode, true);
        var target = request.Target;
        var processor = new AfcSignalProcessing();
        using var display = new AfcIfDisplayAnalyzer();
        double predictedIf = double.NaN;
        var identity = new AfcFt4IdentityCapture();
        while (!token.IsCancellationRequested)
        {
            if (stopped.IsCompleted)
                throw new IOException("Station IF source stopped.", await stopped);
            var update = new AfcUpdateRequest { SessionId = session };
            AfcIfSpectrum? spectrum = null;
            AfcCaptureTarget? change;
            lock (stateGate) { change = pending; pending = null; }
            if (change is not null)
            {
                target = change;
                var generation = buffer.Reset();
                processor = new AfcSignalProcessing();
                predictedIf = double.NaN;
                display.Reset();
                update.Target = new AfcTargetChange { Generation = generation };
                if (target.HasCenterHz) update.Target.CenterHz = target.CenterHz;
            }
            var preset = Validate(target);
            var profile = AfcTrackingProfile.For(mode, target.SsbPilot, preset);
            if (update.Target is null && buffer.Take(profile, DateTime.UtcNow) is { } frame)
            {
                var obs = processor.Analyze(frame.Pcm, mode, frame.Utc, frame.Generation, target.TargetHz, target.SsbPilot, preset, endSample: frame.EndSample, predictedIfHz: predictedIf);
                if (mode == AfcSignalMode.FT4) identity.Observe(obs);
                update.Measurement = new AfcMeasurement
                {
                    SampleUtcMilliseconds = new DateTimeOffset(obs.SampleUtc).ToUnixTimeMilliseconds(), Generation = obs.Generation,
                    IfOffsetHz = obs.IfOffsetHz, SigmaHz = obs.SigmaHz, Confidence = obs.Confidence,
                    AbsoluteReference = obs.HasAbsoluteReference, Ambiguous = obs.Ambiguous, WindowSeconds = obs.WindowSeconds,
                    WindowEndUtcMilliseconds = obs.WindowEndUtc == default ? 0 : new DateTimeOffset(obs.WindowEndUtc).ToUnixTimeMilliseconds(),
                    RelativeReference = obs.HasRelativeReference,
                    RelativeReferenceUtcMilliseconds = obs.RelativeReferenceUtc == default ? 0 : new DateTimeOffset(obs.RelativeReferenceUtc).ToUnixTimeMilliseconds()
                };
                if (double.IsFinite(obs.StatisticalOffsetHz)) update.Measurement.StatisticalOffsetHz = obs.StatisticalOffsetHz;
                if (double.IsFinite(obs.StatisticalSigmaHz)) update.Measurement.StatisticalSigmaHz = obs.StatisticalSigmaHz;
                var frameDisplay = display.Analyze(frame.Pcm, frame.Utc.AddSeconds(frame.Pcm.Length / 96000.0), frame.Generation);
                spectrum = EncodeSpectrum(frameDisplay);
            }
            if (mode == AfcSignalMode.FT4) buffer.ScheduleIdentity(identity);
            var confirmed = mode == AfcSignalMode.FT4 ? identity.Latest(buffer.Generation,DateTime.UtcNow) : null;
            var status = await runner.UpdateAfcAsync(update, token);
            predictedIf = status.HasPredictedIfHz ? status.PredictedIfHz : double.NaN;
            lock (stateGate)
            {
                state.Afc = status;
                state.Ft4Identity = confirmed?.Message ?? "";
                state.Ft4IdentitySlotUtcMs = confirmed is null ? 0 : new DateTimeOffset(confirmed.SlotUtc).ToUnixTimeMilliseconds();
                if (update.Target is not null) state.Spectrum = null;
                else if (spectrum is not null) state.Spectrum = spectrum;
                state.Samples = buffer.Samples;
                state.Detail = update.Measurement is null ? "Waiting for fresh IF window" : "Station IF active";
            }
            await Task.Delay(profile.CadenceMilliseconds, token);
        }
    }

    private static AfcIfSpectrum EncodeSpectrum(AfcIfDisplayFrame frame)
    {
        var result = new AfcIfSpectrum
        {
            EndUtcMs = new DateTimeOffset(frame.EndUtc).ToUnixTimeMilliseconds(), Generation = frame.Generation,
            NoiseFloorDb = frame.NoiseFloorDb, InputRms = frame.InputRms, ClippingFraction = frame.ClippingFraction
        };
        result.RelativeDb.AddRange(frame.RelativeDb);
        result.RawDb.AddRange(frame.RawDb);
        return result;
    }

    internal async Task<AfcCaptureStatus> EndAsync(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            capture?.Cancel();
            if (worker is not null) await worker.WaitAsync(token);
            capture?.Dispose(); capture = null; worker = null;
            return Snapshot();
        }
        finally { gate.Release(); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(Timeout.Infinite, stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { await EndAsync(CancellationToken.None); }
    }
}
