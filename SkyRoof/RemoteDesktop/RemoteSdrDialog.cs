using System.Globalization;
using Grpc.Core;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed class RemoteSdrDialog : RemoteLocalizedForm
{
    private readonly IStationClient client;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBox center = new() { Width = 130, Text = "435000000" };
    private readonly TextBox channel = new() { Width = 130, Text = "435000000" };
    private readonly TextBox rate = new() { Width = 130, Text = "1000000" };
    private readonly TextBox gain = new() { Width = 130 };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(550, 0) };
    private bool busy;

    internal RemoteSdrDialog(IStationClient station)
    {
        client = station;
        Text = "Station SDR";
        ClientSize = new Size(590, 310);
        StartPosition = FormStartPosition.CenterParent;
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        layout.Controls.Add(Field("Center frequency (Hz)", center));
        layout.Controls.Add(Field("Channel frequency (Hz)", channel));
        layout.Controls.Add(Field("Sample rate (samples/s)", rate));
        layout.Controls.Add(Field("Gain (dB, blank = default)", gain));
        var buttons = new FlowLayoutPanel { AutoSize = true };
        buttons.Controls.AddRange([ButtonFor("READ SDR", ReadAsync), ButtonFor("START / RETUNE", StartAsync), ButtonFor("STOP SDR", StopAsync)]);
        layout.Controls.Add(buttons);
        layout.Controls.Add(status);
        Controls.Add(layout);
        Shown += async (_, _) => await RunAsync(ReadAsync);
        FormClosing += (_, _) => lifetime.Cancel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed) { lifetime.Cancel(); lifetime.Dispose(); }
        base.Dispose(disposing);
    }

    private static Control Field(string label, TextBox input)
    {
        var row = new FlowLayoutPanel { AutoSize = true };
        row.Controls.Add(new Label { Text = label, Width = 230 });
        row.Controls.Add(input);
        return row;
    }

    private Button ButtonFor(string label, Func<Task> action)
    {
        var button = new Button { Text = label, AutoSize = true };
        button.Click += async (_, _) => await RunAsync(action);
        return button;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        catch (Exception e) when (e is RpcException or FormatException or OverflowException or OperationCanceledException or ArgumentException)
        { if (!IsDisposed) status.Text = e.Message; }
        finally { busy = false; }
    }

    private async Task ReadAsync() => ShowStatus(await client.ReadSdrAsync(lifetime.Token), true);

    private async Task StartAsync()
    {
        var request = new SdrCaptureRequest
        {
            CenterHz = double.Parse(center.Text, CultureInfo.InvariantCulture),
            ChannelHz = double.Parse(channel.Text, CultureInfo.InvariantCulture),
            SampleRate = int.Parse(rate.Text, CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrWhiteSpace(gain.Text)) request.GainDb = double.Parse(gain.Text, CultureInfo.InvariantCulture);
        ShowStatus(await client.StartSdrAsync(request, lifetime.Token), false);
    }

    private async Task StopAsync() => ShowStatus(await client.StopSdrAsync(lifetime.Token), false);

    private void ShowStatus(SdrStatus result, bool applyFields)
    {
        if (IsDisposed) return;
        status.Text = $"{result.State} · configured {result.Configured} · running {result.Running}\n{result.Detail}";
        if (applyFields && result.Request is { } value)
        {
            center.Text = value.CenterHz.ToString("R", CultureInfo.InvariantCulture);
            channel.Text = value.ChannelHz.ToString("R", CultureInfo.InvariantCulture);
            rate.Text = value.SampleRate.ToString(CultureInfo.InvariantCulture);
            gain.Text = value.HasGainDb ? value.GainDb.ToString("R", CultureInfo.InvariantCulture) : "";
        }
    }
}
