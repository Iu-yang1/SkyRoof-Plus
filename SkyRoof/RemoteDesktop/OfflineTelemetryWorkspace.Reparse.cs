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
        var job = await _client.ReplayStatusAsync(attempt, _lifetime.Token);
        if (ActiveReplay(job)) throw new InvalidOperationException("Complete or stop the selected attempt before reparsing.");
        using var manifest = new MemoryStream();
        await _client.CopyReplayArtifactAsync(new ReplayArtifactRequest { AttemptId = attempt, Name = "attempt.json" }, manifest, _lifetime.Token);
        manifest.Position = 0;
        using var document = await System.Text.Json.JsonDocument.ParseAsync(manifest, cancellationToken: _lifetime.Token);
        int norad = document.RootElement.GetProperty("identity").GetProperty("noradId").GetInt32();
        using var library = new ReplayDefinitionLibraryForm(norad);
        if (library.ShowDialog(this) != DialogResult.OK) return;
        string? definition = library.SelectedDefinition;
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
            await ShowDerivedResultsAsync(destination, token);
        }
        finally { Directory.Delete(temporary, true); }
    }

    private async Task FetchReparseArtifactAsync(string attempt, string name, string folder, CancellationToken token)
    {
        await using var stream = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write);
        await _client.CopyReplayArtifactAsync(new ReplayArtifactRequest { AttemptId = attempt, Name = name }, stream, token);
    }
    private Task OpenDefinitionLibraryAsync()
    {
        using var library = new ReplayDefinitionLibraryForm();
        library.ShowDialog(this);
        return Task.CompletedTask;
    }

    private async Task OpenDerivedResultsAsync()
    {
        using var dialog = new OpenFileDialog { Filter = "JSON Lines|*.jsonl" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await RunOperationAsync(token => ShowDerivedResultsAsync(dialog.FileName, token));
    }

    private async Task ShowDerivedResultsAsync(string path, CancellationToken token)
    {
        var lines = await File.ReadAllLinesAsync(path, token);
        await Task.Run(() =>
        {
            foreach (string line in lines)
            {
                token.ThrowIfCancellationRequested();
                using var document = System.Text.Json.JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.ValueKind != System.Text.Json.JsonValueKind.Object ||
                    !root.TryGetProperty("hex", out var hex) || hex.ValueKind != System.Text.Json.JsonValueKind.String ||
                    !root.TryGetProperty("payloadStatus", out _))
                    throw new InvalidDataException("Expected derived telemetry JSONL.");
                _ = Convert.FromHexString(hex.GetString() ?? "");
            }
        }, token);
        if (_disposed) return;
        using var viewer = new ReplayDerivedResultsForm(path, lines);
        viewer.ShowDialog(this);
    }

}
