using Grpc.Core;
using SkyRoof.Remote.Foundation.Digital;
using SkyRoof.Remote.Ipc;
using SkyRoof.Remote.SignalBus;

namespace SkyRoof.Remote.Station;

public sealed partial class StationAutoQsoWorker : BackgroundService
{
    private readonly AutoQsoRadio radio;
    private readonly ILogger<StationAutoQsoWorker> logger;
    private readonly SemaphoreSlim gate = new(1, 1);
    private AutoQsoJob? active;

    public StationAutoQsoWorker(DspControlForwarder dsp, DeviceControlForwarder device,
        TrackingJobRunner tracking, ILogger<StationAutoQsoWorker> logger)
    {
        radio = new(dsp, device, tracking);
        this.logger = logger;
    }

    internal async Task<AutoQsoStatus> BeginAsync(AutoQsoStart input, CancellationToken token)
    {
        var request = input.Clone();
        var sequence = Validate(request);
        await gate.WaitAsync(token);
        try
        {
            if (active?.Execution is { IsCompleted: false })
                throw new RpcException(new Status(StatusCode.AlreadyExists, "Another station automatic QSO is active."));
            active?.Dispose();
            active = null;
            var ring = OpenResults(request.Mode);
            try
            {
                if (request.Mode == "Q65")
                {
                    request.Rx.Enabled = true;
                    request.Rx.MyCall = request.Call;
                    request.Rx.HisCall = request.Target;
                    await radio.ConfigureQ65Async(request.Rx, token);
                }
                if (request.Mode is "FT8" or "MSK144")
                    await ConfigureNativeReceiverAsync(request, token);
                var job = new AutoQsoJob(request);
                active = job;
                job.Execution = Task.Run(() => RunAsync(job, request, sequence, ring), CancellationToken.None);
                return job.Snapshot();
            }
            catch { ring?.Dispose(); throw; }
        }
        finally { gate.Release(); }
    }

    private static Ft4QsoSequence? Validate(AutoQsoStart request)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.Owner) || !float.IsFinite(request.Gain) || request.Gain is < 0 or > 1)
                throw new ArgumentException("Automatic QSO requires an owner and PCM level.");
            request.Call = request.Call.Trim().ToUpperInvariant();
            request.Target = request.Target.Trim().ToUpperInvariant();
            if (request.Mode == "FT4" && (request.FrequencyHz > 0 || request.TrackingJobId.Length > 0) &&
                float.IsFinite(request.AudioHz) && request.AudioHz is > 0 and < 24000)
                return new Ft4QsoSequence(request.Call, request.Grid, request.Target, request.Attempts);
            if (request.Mode == "Q65" && request.Rx is not null &&
                (request.FrequencyHz > 0 || request.TrackingJobId.Length > 0))
                return Ft4QsoSequence.ForQ65(request.Call, request.Grid, request.Target, request.Attempts);
            return ValidateNative(request);
        }
        catch (ArgumentException error) { throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message)); }
    }

    private async Task RunAsync(AutoQsoJob job, AutoQsoStart request, Ft4QsoSequence? sequence, NamedSignalRing? ring)
    {
        using (ring)
        {
            try
            {
                if (request.Mode == "WSPR")
                {
                    await new WsprBeaconSession(job, request, radio).RunAsync();
                    return;
                }
                if (sequence is null || ring is null)
                    throw new InvalidOperationException("Automatic exchange requires a receiver and QSO sequence.");
                switch (request.Mode)
                {
                    case "FT4":
                        await new Ft4AutoSession(job, request, radio).RunAsync(sequence, ring);
                        break;
                    case "Q65":
                        await new Q65AutoSession(job, request, radio).RunAsync(sequence, request.Rx, ring);
                        break;
                    default:
                        await new NativeAutoSession(job, request, radio).RunAsync(sequence, ring);
                        break;
                }
            }
            catch (Exception error) when (job.Token.IsCancellationRequested &&
                (error is OperationCanceledException || error is RpcException { StatusCode: StatusCode.Cancelled }))
            { await job.PublishAsync("cancelled", new { state = "cancelled" }); }
            catch (Exception error)
            {
                logger.LogWarning(error, "Station automatic QSO {JobId} stopped", job.Id);
                await job.PublishAsync("error", new { state = "error", error = error.Message });
            }
        }
    }

    internal AutoQsoStatus ActiveStatus() => Volatile.Read(ref active)?.Snapshot() ?? new();

    internal AutoQsoStatus Status(AutoQsoQuery query)
    {
        var current = Volatile.Read(ref active);
        var result = current?.Id == query.JobId ? current.Snapshot() : AutoQsoJournal.ReadStatus(query.JobId);
        if (query.Owner.Length > 0 && result.Owner != query.Owner)
            throw new RpcException(new Status(StatusCode.PermissionDenied, "Automatic QSO belongs to another operator."));
        return result;
    }

    internal AutoQsoEvents Events(AutoQsoQuery query) => AutoQsoJournal.ReadEvents(Status(query), query.AfterSequence);

    internal AutoQsoStatus Renew(AutoQsoQuery query)
    {
        var result = Status(query);
        var current = Volatile.Read(ref active);
        if (current?.Id == query.JobId && result.Running) current.Renew();
        return result;
    }

    internal async Task<AutoQsoStatus> StopJobAsync(AutoQsoQuery query, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var result = Status(query);
            if (active?.Id != query.JobId || !result.Running) return result;
            active.Cancel();
            if (active.Execution is not null) await active.Execution.WaitAsync(token);
            return active.Snapshot();
        }
        finally { gate.Release(); }
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        AutoQsoJournal.Recover(logger);
        SkyRoof.Remote.Foundation.Signals.ArchiveRetention.TryRun("SKYROOF_AUTO_QSO_RETENTION_DAYS",
            cutoff => AutoQsoJournal.Prune(cutoff, logger), message => logger.LogWarning("{Retention}", message));
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await gate.WaitAsync(stoppingToken);
                try { if (active?.Execution is { IsCompleted: false } && active.AuthorizationExpired) active.Cancel(); }
                finally { gate.Release(); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            await gate.WaitAsync(CancellationToken.None);
            try
            {
                if (active is not null)
                {
                    active.Cancel();
                    if (active.Execution is not null) await active.Execution;
                    active.Dispose();
                    active = null;
                }
            }
            finally { gate.Release(); }
        }
    }
}
