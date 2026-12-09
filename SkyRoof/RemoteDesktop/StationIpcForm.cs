using System.Globalization;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm : RemoteLocalizedForm
{
    private readonly IStationClient client;
    private readonly CancellationTokenSource lifetime = new();
    private readonly System.Windows.Forms.Timer polling = new() { Interval = 1200 };
    private readonly Label radio = new() { AutoSize = true, Text = "Connecting CAT..." };
    private readonly Label rotator = new() { AutoSize = true, Text = "Connecting rotator..." };
    private readonly Label tracking = new() { AutoSize = true, Text = "Connecting tracking..." };
    private readonly Label status = new() { AutoSize = true };
    private readonly TextBox rx = new() { Width = 120 };
    private readonly TextBox tx = new() { Width = 120 };
    private readonly TextBox mode = new() { Width = 75, Text = "USB" };
    private readonly TextBox az = new() { Width = 75 };
    private readonly TextBox el = new() { Width = 75 };
    private bool refreshing;
    private bool resourcesReleased;
    private readonly RemoteDockWorkspace workspace;

    internal StationIpcForm(string pipe, string? hostOrigin = null)
        : this(new StationIpcClient(pipe), pipe, hostOrigin, true) { }

    internal StationIpcForm(IStationClient stationClient, string name, string? hostOrigin, bool localServer)
    {
        client = stationClient;
        if (hostOrigin is not null) autoHost.Text = hostOrigin;
        Text = "SkyRoof Remote · " + name;
        var workArea = Screen.FromPoint(Cursor.Position).WorkingArea;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(Math.Min(1440, Math.Max(760, workArea.Width - 40)),
            Math.Min(860, Math.Max(520, workArea.Height - 80)));
        MinimumSize = new Size(760, 520);
        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = true, Padding = new Padding(12)
        };
        layout.Controls.Add(radio);
        layout.Controls.Add(Row("RX Hz", rx, ActionButton("SET RX", () => TuneAsync(DeviceOperation.DeviceRxFrequency, rx))));
        layout.Controls.Add(Row("TX Hz", tx, ActionButton("SET TX", () => TuneAsync(DeviceOperation.DeviceTxFrequency, tx))));
        layout.Controls.Add(Row("Mode", mode,
            ActionButton("RX MODE", () => ModeAsync(DeviceOperation.DeviceRxMode)),
            ActionButton("TX MODE", () => ModeAsync(DeviceOperation.DeviceTxMode))));
        layout.Controls.Add(Row(ActionButton("DUALWATCH ON", () => SetDualWatchAsync(true)),
            ActionButton("DUALWATCH OFF", () => SetDualWatchAsync(false)), ActionButton("RADIO PARAMETERS", OpenRadioParametersAsync)));
        layout.Controls.Add(CreateCtcssRow());
        layout.Controls.Add(CreatePttRow());
        layout.Controls.Add(rotator);
        layout.Controls.Add(Row("AZ", az, "EL", el,
            ActionButton("POINT", PointAsync), ActionButton("STOP", StopAsync),
            ActionButton("RC-3040S", OpenRc3040sAsync)));
        layout.Controls.Add(tracking);
        layout.Controls.Add(Row(ActionButton("DIAGNOSTICS", ShowDiagnosticsAsync), ActionButton("STATION SDR", ShowSdrAsync), ActionButton("STATION CAMERA", ShowCameraAsync)));
        layout.Controls.Add(CreateCwRow());
        status.Dock = DockStyle.Bottom;
        status.AutoEllipsis = true;
        status.AutoSize = false;
        status.Height = 28;
        var radioPage = new TabPage("RADIO / ROTATOR");
        radioPage.Controls.Add(layout);
        workspace = new RemoteDockWorkspace(new[]
        {
            radioPage, CreateSignalsPage(), CreateDigitalPage(), CreateTrackingPage(), CreateAutoPage(), CreatePassesPage(), CreateEarthPage(), CreateQsoPage(), CreateRecorderPage(), CreateAfcPage(), CreateArica2Page(), CreateOfflineTelemetryPage()
        }, RemoteLayoutPath(name, hostOrigin, localServer));
        workspace.AddSettingsAction(() =>
        {
            using var dialog = new DesktopStationSettingsDialog(localServer);
            dialog.ShowDialog(this);
            return Task.CompletedTask;
        }, RunAsync);
        Controls.Add(workspace);
        Shown += (_, _) => workspace.OpenInitialLayout();
        Controls.Add(status);
        polling.Tick += async (_, _) => await RefreshAsync();
        Shown += async (_, _) => { polling.Start(); await RefreshAsync(); };
        FormClosing += async (_, e) => await RunAsync(() => ClosePttAsync(e));
        Deactivate += async (_, _) => await ReleasePttAsync();
        FormClosed += (_, _) => ReleaseResources();
        Disposed += (_, _) => ReleaseResources();
    }

    private TabPage CreateOfflineTelemetryPage()
    {
        var page = new TabPage("Offline Telemetry");
        if (client is IOfflineReplayClient replay)
            page.Controls.Add(new OfflineTelemetryWorkspace(replay) { Dock = DockStyle.Fill });
        else
            page.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "Offline telemetry is unavailable on this connection." });
        return page;
    }

    private TabPage CreateArica2Page()
    {
        var page = new TabPage("ARICA-2");
        page.Controls.Add(new RemoteArica2Workspace(client));
        return page;
    }

    private static string RemoteLayoutPath(string name, string? origin, bool localServer)
    {
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{localServer}:{name}:{origin}")));
        return Path.Combine(VE3NEA.Utils.GetUserDataFolder(), "RemoteLayouts", key + ".json");
    }

    private void ReleaseResources()
    {
        if (resourcesReleased) return;
        resourcesReleased = true;
        cwSendCancellation?.Cancel();
        digitalCancellation?.Cancel();
        autoConnection?.Dispose();
        StopSignalStreams();
        passSearch?.Cancel();
        recordingSource?.Cancel();
        replaySource?.Cancel();
        stationDownload?.Cancel();
        wsjtxLogSource?.Cancel();
        afcSource?.Cancel();
        afcInput?.Stop();
        recordingWriter?.Dispose();
        StopFilePlayback();
        StopMicrophone();
        heartbeat.Dispose();
        stationAfcPoll.Dispose();
        polling.Dispose();
        lifetime.Cancel();
        client.Dispose();
        lifetime.Dispose();
    }

    private static FlowLayoutPanel Row(params object[] items)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        foreach (var item in items)
            row.Controls.Add(item is Control control ? control : new Label { Text = item.ToString(), AutoSize = true });
        return row;
    }

    private Button ActionButton(string text, Func<Task> action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += async (_, _) => await RunAsync(action);
        return button;
    }

    private async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (error is RpcException or HttpRequestException or System.Text.Json.JsonException or IOException or InvalidDataException or UnauthorizedAccessException or System.Net.Sockets.SocketException or FormatException or OverflowException or OperationCanceledException or ArgumentException or InvalidOperationException or NAudio.MmException or System.Runtime.InteropServices.COMException)
        {
            if (!IsDisposed) status.Text = error.Message;
        }
    }

    private async Task RefreshAsync()
    {
        if (refreshing || IsDisposed) return;
        refreshing = true;
        try
        {
            await RunAsync(async () => ShowRadio(await client.ReadRadioAsync(lifetime.Token)));
            await RunAsync(async () => ShowRotator(await client.ReadRotatorAsync(lifetime.Token)));
            if (earthLive.Checked) await RunAsync(UpdateEarthAsync);
            await RunAsync(async () =>
            {
                var job = await client.TrackingAsync(lifetime.Token);
                if (!IsDisposed) ShowTrackingJob(job);
                await RefreshScheduleAsync();
            });
        }
        finally { refreshing = false; }
    }

    private async Task TuneAsync(DeviceOperation operation, TextBox value)
    {
        long hz = long.Parse(value.Text, CultureInfo.InvariantCulture);
        ShowRadio(await client.SetRadioAsync(operation, hz, "", lifetime.Token));
    }

    private async Task ModeAsync(DeviceOperation operation) =>
        ShowRadio(await client.SetRadioAsync(operation, 0, mode.Text.Trim(), lifetime.Token));

    private Task OpenRadioParametersAsync()
    {
        using var dialog = new RemoteRadioParametersDialog(client);
        dialog.ShowDialog(this);
        return Task.CompletedTask;
    }

    private async Task SetDualWatchAsync(bool enabled) =>
        ShowRadio(await client.SetDualWatchAsync(enabled, lifetime.Token));

    private async Task PointAsync() =>
        ShowRotator(await client.PointAsync(double.Parse(az.Text, CultureInfo.InvariantCulture),
            double.Parse(el.Text, CultureInfo.InvariantCulture), lifetime.Token));

    private async Task StopAsync() => ShowRotator(await client.StopAsync(lifetime.Token));

    private void ShowRadio(DeviceSnapshot snapshot)
    {
        if (IsDisposed) return;
        UpdateScopeOverlay(snapshot);
        radio.Text = $"RX {snapshot.RxFrequencyHz:N0} Hz {snapshot.RxMode} · TX {snapshot.TxFrequencyHz:N0} Hz {snapshot.TxMode} · {(snapshot.ActualPtt ? "PTT" : "RX")}";
        if (snapshot.OperatingPath.Length > 0) radio.Text += " · " + snapshot.OperatingPath;
        if (snapshot.HasDualwatchEnabled) radio.Text += snapshot.DualwatchEnabled ? " · DUALWATCH ON" : " · DUALWATCH OFF";
        if (rx.Text.Length == 0) rx.Text = snapshot.RxFrequencyHz.ToString(CultureInfo.InvariantCulture);
        if (tx.Text.Length == 0) tx.Text = snapshot.TxFrequencyHz.ToString(CultureInfo.InvariantCulture);
        UpdateCtcssReadback(snapshot);
        status.Text = snapshot.StatusText;
    }

    private void ShowRotator(RotatorPosition position)
    {
        if (IsDisposed) return;
        rotator.Text = position.HasPosition
            ? $"ROT · AZ {position.AzimuthDegrees:F2}° EL {position.ElevationDegrees:F2}° · {(position.ReadbackFresh ? "fresh" : "stale")}"
            : "ROT · no position";
        if (position.StopTransmitted) status.Text = "STOP transmitted; physical stop not independently confirmed.";
    }
}
