using SkyRoof.Remote.Foundation.Timing;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.Remote.Device;

public sealed partial class StationDeviceService
{
    private ILocalWaveformPlayback? _localWaveform;

    // Called with the same command lock as native TX; manual takeover first
    // stops this audio stream, then releases/rekeys the owned RF transaction.
    private Exception? StopLocalWaveformLocked()
    {
        if (_localWaveform is not { } output) return null;
        _localWaveform = null;
        try { output.Stop(); return null; }
        catch (Exception error)
        {
            logger.LogWarning(error, "Local waveform stop failed; release PTT independently.");
            return error;
        }
    }

    internal async Task<TimedTxReceipt> RunLocalWaveformAsync(TimedTxRequest request,
        Func<byte[], ILocalWaveformPlayback> prepare, CancellationToken ct)
    {
        var (id, bytes, _) = ReadTimedWaveform(request);
        if (!request.StartWhenReady) throw new ArgumentException("Local waveform playback is immediate, not UDP slot-timed.");
        using var output = prepare(bytes);
        await SealOnceAsync(id, bytes, ct);
        var command = new DeviceCommand
        {
            Operation = DeviceOperation.DeviceDigitalBegin, TransactionId = id.ToString("N"),
            SessionId = request.SessionId, FrequencyHz = request.FrequencyHz,
            Mode = request.Mode, AudioSource = "WASAPI", RestoreRxFrequencyHz = request.RestoreRxFrequencyHz
        };
        TimedTxReceipt? receipt = null;
        try
        {
            await KeyLocalWaveformAsync(command, output, ct);
            await Task.Delay(250, ct);
            long startedUtc = await StartLocalWaveformAsync(command, output, ct);
            waveformProgress.Report(id, "station-wasapi", 0);
            await AwaitLocalWaveformAsync(command, output, bytes.Length / 96000.0, ct);
            waveformProgress.Report(id, "station-wasapi", bytes.Length / 2);
            await Task.Delay(Tail, ct);
            await ReleaseTimedTxAsync(command);
            receipt = new TimedTxReceipt { JobId = command.TransactionId, State = "completed",
                SourceSamples = bytes.Length / 2, PlaybackBackend = "station-wasapi",
                PlaybackStartedUtcNanoseconds = startedUtc };
            return receipt;
        }
        finally
        {
            try { await ReleaseTimedTxAsync(command); }
            finally { TimedTxHistory.Finish(id, receipt?.State ?? (ct.IsCancellationRequested ? "cancelled" : "failed"), receipt, logger); }
        }
    }

    private async Task KeyLocalWaveformAsync(DeviceCommand command, ILocalWaveformPlayback output, CancellationToken ct)
    {
        await _commands.WaitAsync(ct);
        try
        {
            await RecoverOrphanedPttAsync(ct);
            var result = await BeginAsync(command, true, ct);
            if (result.Changed) ++_revision;
            RequireLocalWaveformOwner(command);
            _timedTransaction = command.TransactionId;
            _localWaveform = output;
        }
        finally { _commands.Release(); }
    }

    private async Task<long> StartLocalWaveformAsync(DeviceCommand command, ILocalWaveformPlayback output, CancellationToken ct)
    {
        await _commands.WaitAsync(ct);
        try
        {
            RequireLocalWaveformOwner(command);
            if (!await cat.ReadPttAsync(ct)) throw new IOException("Station TX was not keyed before audio playback.");
            long started = StationMonotonicClock.UtcNow;
            output.Start();
            return started;
        }
        finally { _commands.Release(); }
    }

    private async Task AwaitLocalWaveformAsync(DeviceCommand command, ILocalWaveformPlayback output,
        double seconds, CancellationToken ct)
    {
        long deadline = StationMonotonicClock.Now + checked((long)((seconds + 5) * 1e9));
        while (!output.Completion.IsCompleted)
        {
            await Task.WhenAny(output.Completion, Task.Delay(300, ct));
            ct.ThrowIfCancellationRequested();
            if (StationMonotonicClock.Now > deadline) throw new TimeoutException("Station local waveform playback timed out.");
            await _commands.WaitAsync(ct);
            try
            {
                RequireLocalWaveformOwner(command);
                if (!output.Completion.IsCompleted)
                    ReportLocalProgress(command, output);
                if (!await cat.ReadPttAsync(ct)) throw new IOException("Station PTT changed during audio playback.");
            }
            finally { _commands.Release(); }
        }
        try { await output.Completion.WaitAsync(ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new InvalidOperationException("Station local waveform was stopped."); }
    }

    private void ReportLocalProgress(DeviceCommand command, ILocalWaveformPlayback output)
    {
        try { waveformProgress.Report(Guid.ParseExact(command.TransactionId, "N"), "station-wasapi", output.RenderedSourceSamples); }
        catch (Exception error) { logger.LogDebug(error, "Local playback position unavailable."); }
    }

    private void RequireLocalWaveformOwner(DeviceCommand command)
    {
        if (_owner is not { } owner || owner.TransactionId != command.TransactionId ||
            owner.SessionId != command.SessionId || !owner.Digital)
            throw new InvalidOperationException("Station waveform was interrupted or TX is busy.");
    }
}
