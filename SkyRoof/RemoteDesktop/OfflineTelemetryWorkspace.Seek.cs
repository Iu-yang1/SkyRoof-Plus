using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private ReplayStart? _seekTemplate;
    private string _seekAttempt = "";
    private readonly Button _jumpPlayback = new() { Text = "Jump playback", AutoSize = true };
    private double? _pendingSeekSeconds;

    private ReplayJob? SeekableJob()
    {
        var jobs = TransportTargets;
        return jobs.Length == 1 && jobs[0].AttemptId == _attempt && jobs[0].AttemptId == _seekAttempt &&
            jobs[0].State is "Ready" or "Running" or "Paused" && _seekTemplate is not null &&
            _info is { SampleRate: > 0 } info && info.Input.RecordingId == jobs[0].RecordingId &&
            _segmentsList.Items.Count == 0 ? jobs[0] : null;
    }

    private void RememberSeekRequest(ReplayStart request, ReplayJob job)
    {
        _seekTemplate = request.Clone();
        _seekTemplate.SessionId = job.SessionId;
        _seekAttempt = job.AttemptId;
        _pendingSeekSeconds = null;
    }

    private void SetSeekTarget(double seconds)
    {
        if (_info is not { SampleRate: > 0 } info) return;
        if (SeekableJob() is { } job)
        {
            _pendingSeekSeconds = Math.Clamp(seconds, 0, Math.Max(0, (job.EndSample - 1) / (double)info.SampleRate));
            _timeDisplay.Text = $"{RemoteUi.Text("Jump target")}: {_pendingSeekSeconds:F3} s";
            _jumpPlayback.Enabled = _operation is null;
            RefreshSeek();
            return;
        }
        if (TransportTargets.Any(ActiveReplay)) return;
        decimal duration = (decimal)info.SampleCount / info.SampleRate;
        _first.Value = Math.Min(_first.Maximum, Math.Max(0, Math.Min(duration - 1m / info.SampleRate, (decimal)seconds)));
        if (_first.Value >= _end.Value) _end.Value = Math.Min(_end.Maximum, duration);
    }

    private async Task JumpPlaybackAsync(CancellationToken token)
    {
        if (SeekableJob() is not { } previous || _seekTemplate is not { } template ||
            _pendingSeekSeconds is not double seconds) return;
        var request = template.Clone();
        request.FirstSample = Math.Clamp((long)Math.Round(seconds * previous.SampleRate), 0, Math.Max(0, previous.EndSample - 1));
        request.EndSample = previous.EndSample;
        request.SessionId = previous.SessionId;
        _pendingSeekSeconds = null;
        _status.Text = RemoteUi.Text("Rebuilding decoder at selected position");
        await _client.ControlReplayAsync(new ReplayControl { AttemptId = previous.AttemptId, Operation = "stop" }, token);
        var stopped = await _client.ReplayStatusAsync(previous.AttemptId, token);
        while (ActiveReplay(stopped))
        {
            await Task.Delay(100, token);
            stopped = await _client.ReplayStatusAsync(previous.AttemptId, token);
        }
        if (stopped.State is not ("Completed" or "Cancelled"))
            throw new InvalidOperationException(stopped.Detail);
        var next = await _client.StartReplayAsync(request, token);
        RememberSeekRequest(request, next);
        _history.Items.Add(new JobChoice(next));
        SelectAttempt(next.AttemptId);
        SetTransport([next]);
        ShowJob(next);
    }
}
