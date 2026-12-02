namespace SkyRoof.RemoteDesktop;

internal sealed partial class RemoteCameraDialog
{
    private readonly Panel videoSurface = new() { Width = 700, Height = 370, BackColor = Color.Black, Visible = false };
    private readonly TextBox mpvPath = new() { Width = 230, Text = Environment.GetEnvironmentVariable("SKYROOF_MPV_PATH") ?? "mpv.exe" };
    private CancellationTokenSource? videoSource;

    private async Task PlayVideoAsync()
    {
        if (videoSource is not null) return;
        var profile = Selected();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        videoSource = source;
        using var player = new OnvifGpuPlayer();
        string? failure = null;
        player.PlaybackFailed += reason =>
        {
            Interlocked.Exchange(ref failure, reason);
            try { source.Cancel(); }
            catch (ObjectDisposedException) { return; }
        };
        try
        {
            live.Checked = false;
            ClearPicture();
            picture.Visible = false;
            videoSurface.Visible = true;
            status.Text = "Opening authenticated station video...";
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(source.Token);
            startup.CancelAfter(TimeSpan.FromSeconds(25));
            using var reply = await camera.OpenVideoAsync(profile, startup.Token);
            await using var input = await reply.Content.ReadAsStreamAsync(startup.Token);
            // The stream pump must use the session token rather than the
            // startup timeout so a healthy video is not stopped after 25 s.
            await player.StartStreamAsync(mpvPath.Text, videoSurface.Handle, input, source.Token);
            if (IsDisposed) return;
            status.Text = "LIVE · D3D11VA · Station fMP4";
            var completed = player.InputCompletion ?? throw new IOException("Camera input stopped.");
            var cancelled = Task.Delay(Timeout.Infinite, source.Token);
            if (await Task.WhenAny(completed, cancelled) == completed)
            {
                await completed;
                if (!source.IsCancellationRequested) throw new EndOfStreamException("Station video ended.");
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { return; }
        finally
        {
            player.Stop();
            videoSource = null;
            if (!IsDisposed)
            {
                videoSurface.Visible = false;
                picture.Visible = true;
                status.Text = failure ?? "Video stopped";
            }
        }
    }

    private Task StopVideoAsync()
    {
        videoSource?.Cancel();
        return Task.CompletedTask;
    }
}
