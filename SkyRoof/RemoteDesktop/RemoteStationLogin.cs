namespace SkyRoof.RemoteDesktop;

// Tokens live only in the channel and this transient prompt, never the profile.
internal static class RemoteStationLogin
{
    internal static StationIpcClient? Connect(string origin, IWin32Window? owner = null) =>
        Connect(origin, out _, owner);

    private static StationIpcClient? Connect(string origin, out string accessToken, IWin32Window? owner = null)
    {
        accessToken = "";
        using var dialog = new RemoteLocalizedForm
        {
            Text = "SkyRoof · Connect to Station", StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(550, 180), FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false
        };
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(12) };
        var token = new TextBox { Width = 510, UseSystemPasswordChar = true };
        var ok = new Button { Text = "CONNECT", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "CANCEL", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.Add(ok); buttons.Controls.Add(cancel);
        layout.Controls.Add(new Label { Text = origin, AutoSize = true });
        layout.Controls.Add(new Label { Text = "Station access token", AutoSize = true });
        layout.Controls.Add(token);
        layout.Controls.Add(RemoteUi.LanguageSelector());
        layout.Controls.Add(buttons);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = ok; dialog.CancelButton = cancel;
        var result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        if (result != DialogResult.OK) return null;
        try
        {
            var entered = token.Text.Trim();
            var client = StationIpcClient.ConnectRemote(new Uri(origin), entered);
            accessToken = entered;
            return client;
        }
        finally { token.Clear(); }
    }

    internal static void Run(DesktopStationSettings profile)
    {
        try
        {
            using var client = Connect(profile.HostOrigin, out var token);
            if (client is null) return;
            var identity = VerifyIdentity(client, profile);
            if (identity is null) return;
            var web = new Uri(profile.EffectiveWebOrigin);
            using var host = new DesktopAutoSession(web, token);
            token = "";
            using var form = new StationIpcForm(client, identity.StationId, profile.EffectiveWebOrigin, false);
            form.AttachLoginHost(host, web);
            Application.Run(form);
        }
        catch (Exception error) when (error is Grpc.Core.RpcException or HttpRequestException or
            ArgumentException or InvalidOperationException or OperationCanceledException)
        {
            MessageBox.Show(error.Message, "Station connection failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
    private static SkyRoof.Remote.Ipc.StationRuntimeIdentity? VerifyIdentity(IStationClient client, DesktopStationSettings profile)
    {
        using var dialog = new RemoteLocalizedForm { Text = "Connecting to Station", ClientSize = new Size(420, 100),
            StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog };
        var status = new Label { Dock = DockStyle.Fill, Text = "Checking station identity…", TextAlign = ContentAlignment.MiddleCenter };
        dialog.Controls.Add(status);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        SkyRoof.Remote.Ipc.StationRuntimeIdentity? identity = null;
        dialog.FormClosing += (_, _) => timeout.Cancel();
        dialog.Shown += async (_, _) =>
        {
            try
            {
                var result = await client.IdentifyAsync(timeout.Token);
                if (dialog.IsDisposed) return;
                if (!string.Equals(result.StationId, profile.StationId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Selected station {profile.StationId}, connected {result.StationId}.");
                identity = result;
                dialog.Close();
            }
            catch (Exception error) when (error is Grpc.Core.RpcException or HttpRequestException or InvalidOperationException or OperationCanceledException)
            {
                if (!dialog.IsDisposed) { status.Text = error.Message; dialog.Text = "Connection failed — close to exit"; }
            }
        };
        dialog.ShowDialog();
        return identity;
    }
}
