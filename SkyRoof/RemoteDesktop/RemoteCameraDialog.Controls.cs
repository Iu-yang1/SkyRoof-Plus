namespace SkyRoof.RemoteDesktop;

internal sealed partial class RemoteCameraDialog
{
    private Control BuildPtzRow()
    {
        var row = new FlowLayoutPanel { AutoSize = true };
        row.Controls.AddRange([step,
            ButtonFor("LEFT", () => MoveAsync(-1, 0, 0)), ButtonFor("RIGHT", () => MoveAsync(1, 0, 0)),
            ButtonFor("UP", () => MoveAsync(0, 1, 0)), ButtonFor("DOWN", () => MoveAsync(0, -1, 0)),
            ButtonFor("ZOOM +", () => MoveAsync(0, 0, 1)), ButtonFor("ZOOM -", () => MoveAsync(0, 0, -1)),
            ButtonFor("STOP PTZ", StopAsync)]);
        return row;
    }

    private async Task SnapshotAsync()
    {
        if (videoSource is not null || snapshotPending || profiles.SelectedItem is not DesktopCameraProfile profile) return;
        snapshotPending = true;
        int generation = profileGeneration;
        try
        {
            using var timeout = TimeoutSource();
            var bytes = await camera.SnapshotAsync(profile, timeout.Token);
            if (IsDisposed || generation != profileGeneration || videoSource is not null) return;
            using var stream = new MemoryStream(bytes);
            using var image = Image.FromStream(stream);
            var bitmap = new Bitmap(image);
            ClearPicture();
            picture.Image = bitmap;
        }
        finally { snapshotPending = false; }
    }

    private async Task MoveAsync(int pan, int tilt, int zoom)
    {
        if (moving) return;
        var profile = Selected();
        moving = true;
        try
        {
            using var timeout = TimeoutSource();
            double amount = (double)step.Value;
            await camera.MoveAsync(profile.Token, amount * pan, amount * tilt, amount * zoom, timeout.Token);
            if (!IsDisposed) status.Text = "Relative move accepted; not position readback.";
        }
        finally { moving = false; }
    }

    private async Task StopAsync()
    {
        var profile = Selected();
        using var timeout = TimeoutSource();
        await camera.StopAsync(profile.Token, timeout.Token);
        if (!IsDisposed) status.Text = "PTZ stop accepted.";
    }
}
