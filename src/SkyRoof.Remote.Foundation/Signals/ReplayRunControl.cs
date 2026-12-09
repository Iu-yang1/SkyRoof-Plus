using System.Diagnostics;

namespace SkyRoof.Remote.Foundation.Signals;

public enum ReplayRunState { Ready, Running, Paused, Cancelling, Finalizing, Completed, Cancelled, Failed }

/// <summary>Cooperative block-boundary control. Pausing preserves the modem and sample position.</summary>
public sealed class ReplayRunControl : IDisposable
{
    private readonly object _sync = new();
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource? _resume;
    private ReplayRunState _state = ReplayRunState.Ready;
    private long _started, _pausedAt, _pausedTicks;
    public ReplayRunState State { get { lock (_sync) return _state; } }
    public CancellationToken Token => _stop.Token;
    public double Speed { get; }

    // Zero means unpaced; positive values specify recording seconds per active wall second.
    public ReplayRunControl(double speed = 0)
    {
        if (!double.IsFinite(speed) || speed < 0) throw new ArgumentOutOfRangeException(nameof(speed));
        Speed = speed;
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_state != ReplayRunState.Ready) throw new InvalidOperationException("Attempt already started.");
            _started = Stopwatch.GetTimestamp();
            _state = ReplayRunState.Running;
        }
    }

    public bool Pause()
    {
        lock (_sync)
        {
            if (_state != ReplayRunState.Running) return false;
            _pausedAt = Stopwatch.GetTimestamp();
            _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _state = ReplayRunState.Paused;
            return true;
        }
    }

    public bool Resume()
    {
        lock (_sync)
        {
            if (_state != ReplayRunState.Paused) return false;
            _pausedTicks += Stopwatch.GetTimestamp() - _pausedAt;
            _state = ReplayRunState.Running;
            _resume?.TrySetResult();
            _resume = null;
            return true;
        }
    }

    public bool Cancel()
    {
        lock (_sync)
        {
            if (_state is not (ReplayRunState.Ready or ReplayRunState.Running or ReplayRunState.Paused)) return false;
            _state = _state == ReplayRunState.Ready ? ReplayRunState.Cancelled : ReplayRunState.Cancelling;
            _resume?.TrySetResult();
        }
        _stop.Cancel();
        return true;
    }

    public async Task WaitAsync(double recordingSeconds, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task? gate;
            double remaining;
            lock (_sync)
            {
                if (_state is ReplayRunState.Cancelling or ReplayRunState.Cancelled)
                    throw new OperationCanceledException(token);
                gate = _state == ReplayRunState.Paused ? (_resume ?? throw new InvalidOperationException("Missing pause gate.")).Task : null;
                remaining = Speed == 0 ? 0 : recordingSeconds / Speed -
                    (Stopwatch.GetTimestamp() - _started - _pausedTicks) / (double)Stopwatch.Frequency;
            }
            if (gate is not null) await gate.WaitAsync(token).ConfigureAwait(false);
            else if (remaining > 0)
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(remaining, 0.05)), token).ConfigureAwait(false);
            else return;
        }
    }

    // Completion is a commit point: cancellation before it wins, after it the
    // archive must finish consistently rather than reporting a cancelled completed attempt.
    public bool TryBeginFinalize()
    {
        lock (_sync)
        {
            if (_state != ReplayRunState.Running) return false;
            _state = ReplayRunState.Finalizing;
            return true;
        }
    }

    public void Finish(ReplayRunState state)
    {
        if (state is not (ReplayRunState.Completed or ReplayRunState.Cancelled or ReplayRunState.Failed))
            throw new ArgumentOutOfRangeException(nameof(state));
        lock (_sync)
        {
            if (_state is ReplayRunState.Completed or ReplayRunState.Cancelled or ReplayRunState.Failed) return;
            _state = _state == ReplayRunState.Cancelling ? ReplayRunState.Cancelled : state;
            _resume?.TrySetResult();
        }
    }

    public void Dispose() => _stop.Dispose();
}
