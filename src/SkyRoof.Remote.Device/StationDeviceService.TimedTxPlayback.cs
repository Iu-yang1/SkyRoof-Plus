using SkyRoof.Remote.Foundation.Timing;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

public sealed partial class StationDeviceService
{
    private async Task<TimedTxReceipt> ExecuteTimedTxAsync(PreparedTimedTx tx, CancellationToken ct)
    {
        long target = tx.Job.ArmedMonotonicNanoseconds ?? throw new InvalidOperationException("Job not armed.");
        using var playbackLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var keyed = new ManualResetEventSlim();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long workerReadyNs = 0, keyedNs = 0;
        var playback = Task.Factory.StartNew(() =>
        {
            workerReadyNs = StationMonotonicClock.Now;
            ready.SetResult();
            keyed.Wait(playbackLifetime.Token);
            return PlayTimedWaveform(tx, target, playbackLifetime.Token);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await ready.Task.WaitAsync(ct);
            // Keying must not depend on a delayed ThreadPool timer continuation.
            // The dedicated worker invokes the existing CAT transaction at the same
            // absolute deadline; PTT confirmation and PCM deadline remain mandatory.
            keyedNs = await Task.Factory.StartNew(() => KeyOnDedicatedWorker(tx, target, keyed, playbackLifetime.Token),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            long first = await playback;
            await StationMonotonicClock.WaitUntilAsync(StationMonotonicClock.Now + Tail.Ticks * 100, ct);
            await ReleaseTimedTxAsync(tx.Command);
            tx.Scheduler.Complete(tx.Job.Id);
            return new() { JobId = tx.Job.Id.ToString("N"), State = "completed",
                ActualFirstPacketUtcNanoseconds = first, SourceSamples = tx.Job.SampleCount, PlaybackBackend = "native-icom-lan" };
        }
        catch
        {
            playbackLifetime.Cancel();
            try { await playback; }
            catch (Exception error) { logger.LogDebug(error, "Timed TX playback stopped during cleanup."); }
            logger.LogWarning("Timed TX {JobId} worker lead={WorkerLeadMs:F3}ms key confirmation lead={KeyLeadMs:F3}ms",
                tx.Job.Id, (target - workerReadyNs) / 1e6, keyedNs == 0 ? double.NaN : (target - keyedNs) / 1e6);
            throw;
        }
        finally
        {
            await ReleaseTimedTxAsync(tx.Command);
        }
    }

    private async Task<long> KeyOnDedicatedWorker(PreparedTimedTx tx, long target, ManualResetEventSlim keyed, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows()) Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        long keyTarget = target - PreparationLead.Ticks * 100;
        StationMonotonicClock.WaitUntil(keyTarget, ct);
        long keyWake = StationMonotonicClock.Now;
        try
        {
            await KeyTimedTxAsync(tx, target, ct).ConfigureAwait(false);
            long confirmed = StationMonotonicClock.Now;
            keyed.Set(); // Release PCM worker here, not on a later pool continuation.
            return confirmed;
        }
        finally
        {
            long ended = StationMonotonicClock.Now;
            logger.LogInformation("Timed TX {JobId} key wake late={WakeMs:F3}ms CAT/gate duration={CatMs:F3}ms remaining={LeadMs:F3}ms",
                tx.Job.Id, (keyWake - keyTarget) / 1e6, (ended - keyWake) / 1e6, (target - ended) / 1e6);
        }
    }

    private async Task KeyTimedTxAsync(PreparedTimedTx tx, long target, CancellationToken ct)
    {
        long gateStart = StationMonotonicClock.Now;
        await _commands.WaitAsync(ct);
        long gateAcquired = StationMonotonicClock.Now;
        try
        {
            await RecoverOrphanedPttAsync(ct);
            if (cat is not NativeIcomCatBackend native || !ReferenceEquals(native.Tx, tx.Audio))
                throw new IOException("Native TX session changed before timed keying.");
            if (StationMonotonicClock.Now > target)
                throw new TimeoutException("Missed timed TX keying deadline.");
            long begin = StationMonotonicClock.Now;
            var result = await BeginAsync(tx.Command, true, ct, async token =>
            {
                await StationMonotonicClock.WaitUntilAsync(target - KeyLead.Ticks * 100, token);
                if (StationMonotonicClock.Now >= target)
                    throw new TimeoutException("CAT preparation missed timed TX keying deadline.");
            });
            logger.LogInformation("Timed TX {JobId} key gate={GateMs:F3}ms recovery={RecoveryMs:F3}ms begin={BeginMs:F3}ms",
                tx.Job.Id, (gateAcquired - gateStart) / 1e6, (begin - gateAcquired) / 1e6,
                (StationMonotonicClock.Now - begin) / 1e6);
            if (result.Changed) ++_revision;
            if (_owner is not { } owner || owner.TransactionId != tx.Command.TransactionId || owner.SessionId != tx.Command.SessionId)
                throw new InvalidOperationException("Digital TX busy or paused.");
            _timedTransaction = tx.Command.TransactionId;
        }
        finally { _commands.Release(); }
    }

    private long PlayTimedWaveform(PreparedTimedTx tx, long target, CancellationToken ct)
    {
        // This is a dedicated thread, so raising its relative priority does
        // not affect the server's thread pool or CAT command workers.
        if (OperatingSystem.IsWindows()) Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        StationMonotonicClock.WaitUntil(target, ct);
        tx.Scheduler.Start(tx.Job.Id, StationMonotonicClock.Now);
        long first = 0, due = target, previousSendNs = 0, maxLateness = 0;
        int frame = 0;
        while (!tx.Waveform.Completed)
        {
            StationMonotonicClock.WaitUntil(due, ct);
            long awake = StationMonotonicClock.Now;
            _commands.Wait(ct);
            try
            {
                if (_owner is not { } owner || owner.TransactionId != tx.Command.TransactionId || owner.SessionId != tx.Command.SessionId ||
                    cat is not NativeIcomCatBackend native || !ReferenceEquals(native.Tx, tx.Audio))
                    throw new InvalidOperationException("Timed TX preempted or native session lost.");
                long acquired = StationMonotonicClock.Now;
                long lateness = acquired - due;
                maxLateness = Math.Max(maxLateness, lateness);
                if (lateness > MaxLatenessNs)
                {
                    logger.LogWarning("Timed TX {JobId} PCM frame {Frame} missed deadline: late={LateMs:F3}ms wake={WakeMs:F3}ms commandGate={GateMs:F3}ms previousSend={SendMs:F3}ms",
                        tx.Job.Id, frame, lateness / 1e6, (awake - due) / 1e6,
                        (acquired - awake) / 1e6, previousSendNs / 1e6);
                    throw new TimeoutException("Timed TX clock missed a PCM deadline; waveform aborted.");
                }
                if (first == 0) first = StationMonotonicClock.UtcNow;
                tx.Waveform.SendNext(ct);
                previousSendNs = StationMonotonicClock.Now - acquired;
                waveformProgress.Report(tx.Job.Id, "native-icom-lan", tx.Waveform.ProcessedSourceSamples);
            }
            finally { _commands.Release(); }
            due += 20_000_000;
            frame++;
        }
        logger.LogInformation("Timed TX {JobId} sent {Frames} PCM frames; max deadline lateness {LateMs:F3}ms", tx.Job.Id, frame, maxLateness / 1e6);
        return first;
    }

    private async Task ReleaseTimedTxAsync(DeviceCommand command)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await _commands.WaitAsync(timeout.Token);
        try
        {
            if (_owner is { } owner && owner.TransactionId == command.TransactionId && owner.SessionId == command.SessionId)
            {
                try
                {
                    if ((await EndAsync(command, true, timeout.Token)).Changed)
                    {
                        ++_revision;
                        if (command.RestoreRxFrequencyHz > 0 && !cat.SupportsDuplexFrequencies)
                        {
                            if (await cat.ReadPttAsync(timeout.Token))
                                throw new IOException("Cannot restore downlink while PTT is asserted.");
                            await cat.SetRxFrequencyAsync(command.RestoreRxFrequencyHz, timeout.Token);
                            _rxHz = _txHz = command.RestoreRxFrequencyHz;
                        }
                    }
                }
                catch
                {
                    // Retain the journal for the lease monitor / next native session.
                    _owner = null;
                    _digitalPaused = true;
                    ++_epoch;
                    ++_revision;
                    throw;
                }
            }
            else if (_owner is null && journal.Exists)
                await RecoverOrphanedPttAsync(timeout.Token);
        }
        finally
        {
            if (_timedTransaction == command.TransactionId) _timedTransaction = null;
            _commands.Release();
        }
    }
}
