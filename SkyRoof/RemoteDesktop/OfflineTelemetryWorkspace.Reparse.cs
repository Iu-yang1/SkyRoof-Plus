using Grpc.Core;
using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private async Task ReparseSelectedAttemptAsync()
    {
        if (_attempt.Length == 0)
        {
            _status.Text = RemoteUi.Text("Select attempt");
            return;
        }
        string attempt = _attempt;
        string? definition = null;
        var choice = MessageBox.Show(this, RemoteUi.Text("Use an imported telemetry definition?"), RemoteUi.Text("Reparse archived frames"),
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (choice == DialogResult.Cancel) return;
        if (choice == DialogResult.Yes)
        {
            using var open = new OpenFileDialog { Filter = "Telemetry definition|*.json" };
            if (open.ShowDialog(this) != DialogResult.OK) return;
            definition = open.FileName;
        }
        using var save = new SaveFileDialog { FileName = $"reparsed-{DateTime.UtcNow:yyyyMMdd-HHmmss}.jsonl",
            Filter = "JSON Lines|*.jsonl" };
        if (save.ShowDialog(this) != DialogResult.OK) return;
        await RunOperationAsync(token => ReparseAttemptAsync(attempt, definition, save.FileName, token));
    }

    private async Task ReparseAttemptAsync(string attempt, string? definition, string destination, CancellationToken token)
    {
        var job = await _client.ReplayStatusAsync(attempt, token);
        if (ActiveReplay(job)) throw new InvalidOperationException("Complete or stop the selected attempt before reparsing.");
        string temporary = Path.Combine(Path.GetTempPath(), "skyroof-reparse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            _status.Text = RemoteUi.Text("Reading archived frames");
            await FetchReparseArtifactAsync(attempt, "attempt.json", temporary, token);
            try { await FetchReparseArtifactAsync(attempt, "raw-frames.jsonl", temporary, token); }
            catch (RpcException error) when (error.StatusCode == StatusCode.NotFound)
            {
                File.Delete(Path.Combine(temporary, "raw-frames.jsonl"));
                await FetchReparseArtifactAsync(attempt, "frames.jsonl", temporary, token);
            }
            long count = await Task.Run(() => TelemetryFrameReparse.RunAsync(temporary, destination, definition, token), token);
            _status.Text = $"{RemoteUi.Text("Reparsed frames")}: {count:N0}";
        }
        finally { Directory.Delete(temporary, true); }
    }

    private async Task FetchReparseArtifactAsync(string attempt, string name, string folder, CancellationToken token)
    {
        await using var stream = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write);
        await _client.CopyReplayArtifactAsync(new ReplayArtifactRequest { AttemptId = attempt, Name = name }, stream, token);
    }
}
