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
    private readonly CheckBox auto = new() { AutoSize = true };
    private readonly NumericUpDown attempts = Number(1, 20, 5);
    private readonly CheckBox q65Cat = new() { AutoSize = true };
    private readonly DataGridView rxMessages = new() { Dock = DockStyle.Fill, ReadOnly = true,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect };
    private readonly DataGridView decoded = new() { Dock = DockStyle.Fill, ReadOnly = true,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly Q65ConsoleSession session = new();
    private bool astroBusy;
    private readonly NumericUpDown report = Number(-50, 50, -20);
    private volatile bool closed;

    public Q65ConsolePanel(Context ctx)
    {
        this.ctx = ctx;
        Text = TabText = "Q65 RX / TX";
        Name = "Q65ConsolePanel";
        Width = 1060;
        Height = 680;
        MinimumSize = new Size(960, 560);
        AutoScaleMode = AutoScaleMode.Dpi;
        mode.Items.AddRange(Q65Codec.Submodes.Cast<object>().ToArray());
        mode.SelectedItem = "60B";
        rxDevice.Items.Add(new DeviceChoice("", "SDR AF"));
        rxDevice.Items.Add(new DeviceChoice(Q65ConsoleSession.NativeLanDeviceId, "Icom LAN/WLAN AF / IF→AF"));
        rxDevice.DisplayMember = txDevice.DisplayMember = nameof(DeviceChoice.Name);
        rxDevice.Items.AddRange(Soundcard.ListDevices(DataFlow.Capture).Select(d => (object)new DeviceChoice(d.Id, d.Name)).ToArray());
        txDevice.Items.Add(new DeviceChoice(IcomNativeWaveform.DeviceId, "Icom LAN/WLAN TX"));
        txDevice.Items.AddRange(Soundcard.ListDevices(DataFlow.Render).Select(d => (object)new DeviceChoice(d.Id, d.Name)).ToArray());
        rxDevice.SelectedIndex = 0;
        txDevice.SelectedIndex = -1;
        rfMHz.DecimalPlaces = 6;
        rfMHz.Increment = .000001M;
        rfMHz.Width = 115;
        message.Text = $"CQ {ctx.Settings.User.Call} {ctx.Settings.User.Square[..Math.Min(4, ctx.Settings.User.Square.Length)]}";
        BuildLayout();
        RestorePreferences();
        GenerateMessages();
        UiLocalizationService.Bind(this, Localize);
        foreach (var number in new[] { rxHz, tolerance, drift }) number.ValueChanged += (_, _) => UpdateRxConfiguration();
        foreach (var check in new[] { avg, ap, eme }) check.CheckedChanged += (_, _) => UpdateRxConfiguration();
        dxCall.TextChanged += (_, _) => UpdateRxConfiguration();
        dxGrid.TextChanged += (_, _) => UpdateRxConfiguration();
        mode.SelectedIndexChanged += (_, _) => RestartRxIfMonitoring();
        rxDevice.SelectedIndexChanged += (_, _) => RestartRxIfMonitoring();
        start.Click += (_, _) => { if (!session.State.Receiving) StartReceive(); };
        stopRx.Click += (_, _) => StopReceive();
        send.Click += async (_, _) => { if (session.State.TransmissionActive) session.CancelTransmission(); else await SendAsync(automatic: auto.Checked); };
        q65Cat.CheckedChanged += (_, _) =>
        {
            if (q65Cat.Checked && SelectedDoppler == Q65DopplerMode.None)
                SelectDoppler(Q65DopplerMode.NominalCat);
            ChangeDoppler();
        };
        dopplerMode.SelectedIndexChanged += (_, _) => { if (!localizingDoppler) ChangeDoppler(); };
        halt.Click += (_, _) => session.CancelTransmission();
        auto.CheckedChanged += (_, _) => OnAutoChanged();

        timer.Tick += async (_, _) => await RefreshAstronomyAsync();
        timer.Start();
        ctx.Runtime.NativeLanAfAvailable += session.PushNativeLan;
        ctx.Q65ConsolePanel = this;
        ctx.Presentation.SetPanelOpen(DesktopPanel.Q65Console, true);
        FormClosing += (_, _) => CloseSession();
        Disposed += (_, _) => CloseSession(save: false);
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

    private void Post(Action action)
    {
        if (closed || !IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(() => { if (!closed) action(); }); }
        catch (InvalidOperationException) when (closed || IsDisposed) { }
    }

    private void CloseSession(bool save = true)
    {
        if (closed) return;
        if (save) SavePreferences();
        closed = true;
        ctx.Runtime.NativeLanAfAvailable -= session.PushNativeLan;
        timer.Stop();
        timer.Dispose();
        if (save) StopReceive(); else session.StopReceive();
        session.CancelTransmission();
        if (!session.State.TransmissionActive) ReleaseDoppler();
        if (ReferenceEquals(ctx.Q65ConsolePanel, this)) ctx.Q65ConsolePanel = null;
        ctx.Presentation.SetPanelOpen(DesktopPanel.Q65Console, false);
    }
}
