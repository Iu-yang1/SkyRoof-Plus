namespace SkyRoof.RemoteDesktop;

internal sealed partial class RemoteCameraDialog : RemoteLocalizedForm
{
    private readonly DesktopCameraClient camera;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ComboBox profiles = new() { Width = 310, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox live = new() { Text = "Live snapshots", AutoSize = true };
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 1500 };
    private readonly PictureBox picture = new() { Width = 700, Height = 370, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(700, 0) };
    private readonly NumericUpDown step = new() { Minimum = 0.01m, Maximum = 1, Value = 0.1m, DecimalPlaces = 2, Increment = 0.01m, Width = 80 };
    private bool loading;
    private bool snapshotPending;
    private bool moving;
    private int profileGeneration;

    internal RemoteCameraDialog(DesktopCameraClient camera)
    {
        this.camera = camera;
        Text = "Station ONVIF camera";
        ClientSize = new Size(755, 580);
        StartPosition = FormStartPosition.CenterParent;
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        var actions = new FlowLayoutPanel { AutoSize = true };
        actions.Controls.AddRange([ButtonFor("DISCOVER", DiscoverAsync), ButtonFor("LOAD PROFILES", LoadAsync), profiles]);
        layout.Controls.Add(actions);
        var snapshots = new FlowLayoutPanel { AutoSize = true };
        snapshots.Controls.AddRange([ButtonFor("SNAPSHOT", SnapshotAsync), live]);
        layout.Controls.Add(snapshots);
        var playback = new FlowLayoutPanel { AutoSize = true };
        playback.Controls.AddRange([ButtonFor("PLAY VIDEO", PlayVideoAsync), ButtonFor("STOP VIDEO", StopVideoAsync), mpvPath]);
        layout.Controls.Add(playback);
        layout.Controls.Add(BuildPtzRow());
        layout.Controls.Add(status);
        layout.Controls.Add(picture);
        layout.Controls.Add(videoSurface);
        Controls.Add(layout);
        profiles.SelectedIndexChanged += (_, _) => { profileGeneration++; videoSource?.Cancel(); ClearPicture(); };
        live.CheckedChanged += (_, _) =>
        {
            if (live.Checked) videoSource?.Cancel();
            refresh.Enabled = live.Checked;
        };
        refresh.Tick += async (_, _) => await RunAsync(SnapshotAsync);
        FormClosing += (_, _) => { refresh.Stop(); lifetime.Cancel(); };
    }

    private Button ButtonFor(string label, Func<Task> action)
    {
        var button = new Button { Text = label, AutoSize = true };
        button.Click += async (_, _) => await RunAsync(action);
        return button;
    }

    private async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or
            System.Text.Json.JsonException or ArgumentException or InvalidOperationException or
            System.ComponentModel.Win32Exception or NotSupportedException)
        { if (!IsDisposed) status.Text = error.Message; }
    }

    private async Task LoadAsync()
    {
        if (loading) return;
        loading = true;
        try
        {
            using var timeout = TimeoutSource();
            var values = await camera.ProfilesAsync(timeout.Token);
            if (IsDisposed) return;
            profiles.Items.Clear();
            profiles.Items.AddRange(values.Cast<object>().ToArray());
            if (profiles.Items.Count > 0) profiles.SelectedIndex = 0;
            status.Text = $"{values.Length} profiles";
        }
        finally { loading = false; }
    }

    private async Task DiscoverAsync()
    {
        using var timeout = TimeoutSource();
        var result = await camera.DiscoverAsync(timeout.Token);
        if (!IsDisposed) status.Text = result.Devices.Length == 0 ? "No devices discovered." :
            string.Join(Environment.NewLine, result.Devices.Select(d => d.Endpoint + " " + d.Scope));
    }

    private CancellationTokenSource TimeoutSource()
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        source.CancelAfter(TimeSpan.FromSeconds(15));
        return source;
    }

    private DesktopCameraProfile Selected() => profiles.SelectedItem as DesktopCameraProfile ??
        throw new InvalidOperationException("Load and select a camera profile.");

    private void ClearPicture()
    {
        var old = picture.Image;
        picture.Image = null;
        old?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            refresh.Dispose();
            lifetime.Cancel();
            ClearPicture();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
