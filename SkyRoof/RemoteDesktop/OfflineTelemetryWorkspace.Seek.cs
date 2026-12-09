using Google.Protobuf;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private ReplayStart? _seekTemplate;
    private string _seekAttempt = "";
    private readonly Button _jumpPlayback = new() { Text = "Jump playback", AutoSize = true };
    private double? _pendingSeekSeconds;

    private ReplayJob? SeekableJob() => TransportTargets.FirstOrDefault(job => job.AttemptId == _attempt &&
        job.SampleRate > 0 && job.EndSample > 0 && job.State is "Ready" or "Running" or "Paused");

    private double SeekDuration => SeekableJob() is { } job ? job.EndSample / (double)job.SampleRate :
        _info is { SampleRate: > 0 } info ? info.SampleCount / (double)info.SampleRate : 0;

    private void RememberSeekRequest(ReplayStart request, ReplayJob job)
    {
        _seekTemplate = request.Clone();
        _seekTemplate.SessionId = job.SessionId;
        _seekAttempt = job.AttemptId;
        _pendingSeekSeconds = null;
    }

    private void SetSeekTarget(double seconds)
    {
        if (SeekableJob() is { } job)
        {
            _pendingSeekSeconds = Math.Clamp(seconds, 0, Math.Max(0, (job.EndSample - 1) / (double)job.SampleRate));
            _timeDisplay.Text = $"{RemoteUi.Text("Jump target")}: {_pendingSeekSeconds:F3} s";
            _jumpPlayback.Enabled = _operation is null;
            RefreshSeek();
            return;
        }
        if (TransportTargets.Any(ActiveReplay) || _info is not { SampleRate: > 0 } info) return;
        decimal duration = (decimal)info.SampleCount / info.SampleRate;
        _first.Value = Math.Min(_first.Maximum, Math.Max(0, Math.Min(duration - 1m / info.SampleRate, (decimal)seconds)));
        if (_first.Value >= _end.Value) _end.Value = Math.Min(_end.Maximum, duration);
    }

    private async Task JumpPlaybackAsync(CancellationToken token)
    {
        if (SeekableJob() is not { } previous || _pendingSeekSeconds is not double seconds) return;
        var originalGroup = TransportTargets.ToArray();
        var request = await FrozenRequestAsync(previous, token);
        if (request.HistoricalDoppler is not null) request.FrequencyTrack.Clear();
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
        var group = originalGroup.Select(job => job.AttemptId == previous.AttemptId ? next : job).ToArray();
        _batchIds = _batchIds.Select(id => id == previous.AttemptId ? next.AttemptId : id).ToArray();
        _autoRecoveryJobs = _autoRecoveryJobs.Select(id => id == previous.AttemptId ? next.AttemptId : id).ToArray();
        SetTransport(group.Any(job => job.AttemptId == next.AttemptId) ? group : [next]);
        ShowJob(next);
    }
    private async Task<ReplayStart> FrozenRequestAsync(ReplayJob job, CancellationToken token)
    {
        if (_seekAttempt == job.AttemptId && _seekTemplate is not null) return _seekTemplate.Clone();
        using var manifest = new MemoryStream();
        await _client.CopyReplayArtifactAsync(new ReplayArtifactRequest { AttemptId = job.AttemptId, Name = "request.json" }, manifest, token);
        return JsonParser.Default.Parse<ReplayStart>(System.Text.Encoding.UTF8.GetString(manifest.ToArray()));
    }

}
