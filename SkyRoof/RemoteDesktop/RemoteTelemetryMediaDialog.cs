using NAudio.Wave;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class RemoteTelemetryMediaDialog : Form
{
    private readonly DesktopTelemetryMediaClient media;
    private readonly CancellationTokenSource lifetime = new();
    private readonly NumericUpDown norad = new() { Minimum = 1, Maximum = int.MaxValue, Width = 100 };
    private readonly DateTimePicker day = new() { Format = DateTimePickerFormat.Short, Width = 125 };
    private readonly ListBox products = new() { Width = 700, Height = 135 };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(700, 0) };
    private readonly PictureBox picture = new() { Width = 700, Height = 310, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly TextBox text = new() { Width = 700, Height = 120, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Visible = false };
    private string? next;
    private bool busy;
    private DesktopTelemetryProduct? loaded;
    private byte[]? payload;
    private WaveFileReader? audio;
    private WaveOutEvent? output;

    internal RemoteTelemetryMediaDialog(DesktopTelemetryMediaClient mediaClient, int satellite)
    {
        media = mediaClient;
        Text = "Decoded telemetry media · UTC";
        ClientSize = new Size(755, 640);
        StartPosition = FormStartPosition.CenterParent;
        norad.Value = Math.Max(1, satellite);
        day.Value = DateTime.UtcNow.Date;
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        var filters = new FlowLayoutPanel { AutoSize = true };
        filters.Controls.AddRange([new Label { Text = "NORAD", AutoSize = true }, norad, new Label { Text = "UTC DATE", AutoSize = true }, day,
            ButtonFor("LOAD MEDIA", () => LoadAsync(false)), ButtonFor("OLDER MEDIA", () => LoadAsync(true))]);
        layout.Controls.Add(filters);
        layout.Controls.Add(products);
        var actions = new FlowLayoutPanel { AutoSize = true };
        actions.Controls.AddRange([ButtonFor("PREVIEW", PreviewAsync), ButtonFor("STOP AUDIO", StopAudioAsync), ButtonFor("SAVE PRODUCT", SaveAsync)]);
        layout.Controls.Add(actions);
        layout.Controls.Add(status);
        layout.Controls.Add(picture);
        layout.Controls.Add(text);
        Controls.Add(layout);
        norad.ValueChanged += (_, _) => ResetCatalog();
        day.ValueChanged += (_, _) => ResetCatalog();
        products.SelectedIndexChanged += (_, _) => ClearPreview();
        FormClosing += (_, _) => lifetime.Cancel();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            lifetime.Cancel();
            ClearPreview();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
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
        norad.Enabled = day.Enabled = products.Enabled = false;
        try { await action(); }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or
            System.Text.Json.JsonException or ArgumentException or InvalidOperationException or OperationCanceledException or NAudio.MmException)
        { if (!IsDisposed) status.Text = error.Message; }
        finally
        {
            busy = false;
            if (!IsDisposed) norad.Enabled = day.Enabled = products.Enabled = true;
        }
    }

    private void ResetCatalog()
    {
        next = null;
        products.Items.Clear();
        ClearPreview();
        status.Text = "Load media for the selected satellite and date.";
    }

    private async Task LoadAsync(bool older)
    {
        if (older && next is null) { status.Text = "No older products."; return; }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var page = await media.ListAsync((int)norad.Value, day.Value.Date, older ? next : null, timeout.Token);
        if (IsDisposed) return;
        products.Items.Clear();
        products.Items.AddRange(page.Items.Cast<object>().ToArray());
        next = page.Next;
        if (products.Items.Count > 0) products.SelectedIndex = 0;
        status.Text = $"{products.Items.Count} products · {(next is null ? "last page" : "older products available")}";
    }

    private DesktopTelemetryProduct Selected() => products.SelectedItem as DesktopTelemetryProduct
        ?? throw new InvalidOperationException("Select a media product.");
}
