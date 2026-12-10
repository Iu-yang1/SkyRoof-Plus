using Grpc.Core;
using SkyRoof.Remote.Foundation.Signals;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private async Task ExportFramesFormatAsync(string format)
    {
        if (_attempt.Length == 0) return;
        string attempt = _attempt;
        string extension = ReplayFrameExport.Extension(format);
        using var dialog = new SaveFileDialog { FileName = "telemetry-" + attempt + extension, Filter = format.ToUpperInvariant() + "|*" + extension, OverwritePrompt = false };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await RunOperationAsync(async token =>
        {
            var job = await _client.ReplayStatusAsync(attempt, token);
            if (ActiveReplay(job)) throw new InvalidOperationException("Complete or stop the attempt before exporting.");
            string temporary = Path.GetTempFileName();
            try
            {
                await using (var stream = File.Open(temporary, FileMode.Create))
                {
                    try { await _client.CopyReplayArtifactAsync(new ReplayArtifactRequest { AttemptId = attempt, Name = format == "csv" ? "frames.jsonl" : "raw-frames.jsonl" }, stream, token); }
                    catch (RpcException error) when (error.StatusCode == StatusCode.NotFound && format != "csv")
                    {
                        stream.SetLength(0);
                        stream.Position = 0;
                        await _client.CopyReplayArtifactAsync(new ReplayArtifactRequest { AttemptId = attempt, Name = "frames.jsonl" }, stream, token);
                    }
                }
                var count = await ReplayFrameExport.RunAsync(temporary, dialog.FileName, format, token);
                _status.Text = $"Exported {count.Written:N0} frames; skipped {count.Skipped:N0}.";
            }
            finally { File.Delete(temporary); }
        });
    }
}
