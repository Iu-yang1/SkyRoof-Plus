using NAudio.CoreAudioApi;
using SkyRoof.Remote.Dsp;
using SkyRoof.Remote.Ipc;
using VE3NEA;
using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof;

internal sealed partial class Q65ConsolePanel : DockContent
{
    private readonly Context ctx;
    private sealed record DeviceChoice(string Id, string Name);
    private readonly ComboBox mode = Choice(80), rxDevice = Choice(220), txDevice = Choice(220);
    private readonly NumericUpDown rxHz = Number(100, 4000, 1500), txHz = Number(100, 4000, 1500),
        tolerance = Number(1, 1000, 100), gain = Number(1, 100, 25), delay = Number(0, 2000, 100),
        rfMHz = Number(1, 100000, 432), drift = Number(0, 100, 0);
    private readonly CheckBox avg = new() { Text = "AVG", AutoSize = true, Checked = true },
        eme = new() { Text = "EME delay", AutoSize = true, Checked = true },
        ap = new() { Text = "AP", AutoSize = true, Checked = true },
        odd = new() { Text = "Odd TX slot", AutoSize = true };
    private readonly TextBox dxCall = new() { Width = 95 }, dxGrid = new() { Width = 90 },
        message = new() { Width = 260 };
    private readonly Label rxStatus = new() { AutoSize = true, Text = "RX stopped" },
        txStatus = new() { AutoSize = true, Text = "TX idle" },
        astro = new() { AutoSize = true, Text = "Moon data" };
    private readonly Button start = new() { Text = "Start RX", AutoSize = true },
        stopRx = new() { Text = "Stop RX", AutoSize = true },
        send = new() { Text = "TX next slot", AutoSize = true },
        halt = new() { Text = "Halt TX", AutoSize = true };
    private readonly Button auto = new() { Text = "Auto QSO", AutoSize = true };
    private readonly NumericUpDown attempts = Number(1, 20, 5);
    private readonly CheckBox q65Cat = new() { Text = "Q65 CAT", AutoSize = true },
        catDoppler = new() { Text = "EME Doppler", AutoSize = true };
    private readonly Q65Waterfall waterfall = new() { Dock = DockStyle.Fill };
    private readonly DataGridView decoded = new() { Dock = DockStyle.Fill, ReadOnly = true,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private InputSoundcard<float>? input;
    private LocalQ65Receive? receiver;
    private bool sdr;
    private bool astroBusy;
    private readonly NumericUpDown report = Number(-50, 49, -20);
    private float[]? latestSpectrum;
    private CancellationTokenSource? tx;
    private volatile bool closed;

    public Q65ConsolePanel(Context ctx)
    {
        this.ctx = ctx;
        Text = TabText = "Q65 RX / TX";
        Name = "Q65ConsolePanel";
        Width = 1060;
        Height = 740;
        mode.Items.AddRange(Q65Codec.Submodes.Cast<object>().ToArray());
        mode.SelectedItem = "60B";
        rxDevice.Items.Add(new DeviceChoice("", "SDR AF"));
        rxDevice.DisplayMember = txDevice.DisplayMember = nameof(DeviceChoice.Name);
        rxDevice.Items.AddRange(Soundcard.ListDevices(DataFlow.Capture).Select(d => (object)new DeviceChoice(d.Id, d.Name)).ToArray());
        txDevice.Items.AddRange(Soundcard.ListDevices(DataFlow.Render).Select(d => (object)new DeviceChoice(d.Id, d.Name)).ToArray());
        rxDevice.SelectedIndex = 0;
        txDevice.SelectedIndex = -1;
        rfMHz.DecimalPlaces = 6;
        rfMHz.Increment = .000001M;
        rfMHz.Width = 115;
        message.Text = $"CQ {ctx.Settings.User.Call} {ctx.Settings.User.Square[..Math.Min(4, ctx.Settings.User.Square.Length)]}";
        BuildLayout();
        start.Click += (_, _) => StartReceive();
        stopRx.Click += (_, _) => StopReceive();
        send.Click += async (_, _) => await SendAsync();
        auto.Click += async (_, _) => await SendAsync(automatic: true);
        q65Cat.CheckedChanged += (_, _) =>
        {
            if (!q65Cat.Checked) catDoppler.Checked = false;
            ChangeDoppler();
        };
        catDoppler.CheckedChanged += (_, _) =>
        {
            if (catDoppler.Checked) q65Cat.Checked = true;
            ChangeDoppler();
        };
        halt.Click += (_, _) => tx?.Cancel();
        waterfall.MouseDown += (_, e) => rxHz.Value = Math.Clamp(e.X * 4000 / Math.Max(1, waterfall.Width), 100, 4000);
        timer.Tick += async (_, _) => await RefreshAstronomyAsync();
        timer.Start();
        ctx.Q65ConsolePanel = this;
        ctx.Presentation.SetPanelOpen(DesktopPanel.Q65Console, true);
        FormClosing += (_, _) => CloseSession();
    }

    private static ComboBox Choice(int width) => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
    private static NumericUpDown Number(int min, int max, int value) =>
        new() { Minimum = min, Maximum = max, Value = value, Width = 75 };
    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 8, 3, 0) };
    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        row.Controls.AddRange(controls);
        return row;
    }

    private void BuildLayout()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new Padding(5) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
        for (int i = 0; i < 5; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(Row(Caption("Submode"), mode, Caption("RX AF"), rxHz, Caption("Tolerance"), tolerance,
            avg, ap, eme, Caption("Max drift"), drift, rxDevice, start, stopRx), 0, 0);
        layout.Controls.Add(waterfall, 0, 1);
        foreach (string title in new[] { "UTC", "SNR dB", "DT s", "AF Hz", "AP", "Message" })
            decoded.Columns.Add(title, title);
        decoded.Columns[5].FillWeight = 300;
        layout.Controls.Add(decoded, 0, 2);
        layout.Controls.Add(Row(rxStatus), 0, 3);
        layout.Controls.Add(Row(Caption("DX call"), dxCall, Caption("DX grid"), dxGrid, Caption("USB dial MHz"), rfMHz, q65Cat, catDoppler), 0, 4);
        layout.Controls.Add(Row(Caption("TX AF"), txHz, Caption("Gain %"), gain, Caption("AF delay ms"), delay,
            odd, txDevice, message, send, auto, Caption("Attempts"), attempts, halt, txStatus), 0, 5);
        layout.Controls.Add(Row(Caption("Report"), report, Macro("CQ", 0), Macro("Call", 1),
            Macro("Report", 2), Macro("R report", 3), Macro("RR73", 4), Macro("73", 5)), 0, 6);
        layout.Controls.Add(Row(astro), 0, 7);
        Controls.Add(layout);
    }

    private Button Macro(string caption, int kind)
    {
        var button = new Button { Text = caption, AutoSize = true };
        button.Click += (_, _) =>
        {
            string own = ctx.Settings.User.Call.Trim().ToUpperInvariant();
            string peer = dxCall.Text.Trim().ToUpperInvariant();
            string grid = ctx.Settings.User.Square[..Math.Min(4, ctx.Settings.User.Square.Length)].ToUpperInvariant();
            string snr = ((int)report.Value).ToString("+00;-00;+00", System.Globalization.CultureInfo.InvariantCulture);
            message.Text = kind switch
            {
                0 => $"CQ {own} {grid}",
                1 => $"{peer} {own} {grid}",
                2 => $"{peer} {own} {snr}",
                3 => $"{peer} {own} R{snr}",
                4 => $"{peer} {own} RR73",
                _ => $"{peer} {own} 73"
            };
        };
        return button;
    }

    private void Post(Action action)
    {
        if (closed || !IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(() => { if (!closed) action(); }); }
        catch (InvalidOperationException) when (closed || IsDisposed) { }
    }

    private void CloseSession()
    {
        closed = true;
        timer.Stop();
        timer.Dispose();
        StopReceive();
        tx?.Cancel();
        if (tx == null) ReleaseDoppler();
        ctx.Q65ConsolePanel = null;
        ctx.Presentation.SetPanelOpen(DesktopPanel.Q65Console, false);
    }
}
