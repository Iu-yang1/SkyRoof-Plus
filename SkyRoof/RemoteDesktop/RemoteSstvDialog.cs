using SkyRoof.SSTV;
using VE3NEA.SkySSTV;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class RemoteSstvDialog : RemoteLocalizedForm
{
    private readonly IStationClient client;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SstvAudioReceiveSession receiver = new();
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 100 };
    private readonly PictureBox image = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 32 };
    private readonly ComboBox modes = new() { Width = 145, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox afc = new() { Text = "VIS AFC", Checked = true, AutoSize = true };
    private readonly NumericUpDown pitch = new() { Minimum = -500, Maximum = 500, Width = 70 };
    private CancellationTokenSource? rx;
    private (Bitmap Bitmap, string Label)? pendingImage;
    private readonly object imageGate = new();
    private bool closing;
    private Bitmap? txImage;

    internal RemoteSstvDialog(IStationClient client)
    {
        this.client = client;
        Text = "SSTV · Station AF";
        ClientSize = new Size(900, 620);
        StartPosition = FormStartPosition.CenterParent;
        modes.Items.AddRange(SstvTxModeProfile.All.Cast<object>().ToArray());
        modes.SelectedIndex = 0;
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        bar.Controls.AddRange([ButtonFor("START RX", ReceiveAsync), ButtonFor("STOP RX", StopRxAsync),
            modes, ButtonFor("MANUAL MODE", ManualAsync), afc, pitch,
            ButtonFor("SAVE IMAGE", SaveAsync), ButtonFor("LOAD TX IMAGE", LoadTxAsync),
            ButtonFor("EXPORT WAV", ExportAsync), ButtonFor("SEND IMAGE", SendAsync), ButtonFor("STOP TX", StopTxAsync)]);
        Controls.Add(image);
        Controls.Add(status);
        Controls.Add(bar);
        afc.CheckedChanged += (_, _) => receiver.AutoVisEnabled = afc.Checked;
        pitch.ValueChanged += (_, _) => receiver.ManualCorrectionHz = (int)pitch.Value;
        receiver.ImageAvailable += OnNativeImage;
        receiver.RasterImageAvailable += OnRasterImage;
        refresh.Tick += (_, _) => RenderPending();
        refresh.Start();
        FormClosing += (_, _) => { closing = true; lifetime.Cancel(); };
    }

    private Button ButtonFor(string text, Func<Task> action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception error) when (error is Grpc.Core.RpcException or IOException or
                InvalidOperationException or ArgumentException or OperationCanceledException)
            { if (!IsDisposed) status.Text = error.Message; }
        };
        return button;
    }

    private void OnNativeImage(SstvImageEvent value)
    {
        if (!value.Final && value.ValidRows % 12 != 0) return;
        OfferImage(value.Image.ToBitmap(), $"{value.Mode} · rows {value.ValidRows} · final {value.Final}");
    }

    private void OnRasterImage(Bitmap bitmap, string mode, bool final, double offset) =>
        OfferImage(bitmap, $"{mode} · AFC {offset:F1} Hz · final {final}");

    private void OfferImage(Bitmap bitmap, string label)
    {
        lock (imageGate)
        {
            if (closing) { bitmap.Dispose(); return; }
            pendingImage?.Bitmap.Dispose();
            pendingImage = (bitmap, label);
        }
    }

    private void RenderPending()
    {
        (Bitmap Bitmap, string Label)? next;
        lock (imageGate) { next = pendingImage; pendingImage = null; }
        if (next is not { } value) return;
        image.Image?.Dispose();
        image.Image = value.Bitmap;
        status.Text = value.Label;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            lock (imageGate) { closing = true; pendingImage?.Bitmap.Dispose(); pendingImage = null; }
            lifetime.Cancel();
            refresh.Dispose();
            receiver.Dispose();
            image.Image?.Dispose();
            txImage?.Dispose();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
