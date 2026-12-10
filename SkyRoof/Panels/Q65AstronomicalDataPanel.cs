using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof;

internal sealed class Q65AstronomicalDataPanel : DockContent
{
    private readonly Context ctx;
    private readonly TextBox data = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 270 };
    private readonly CheckBox tracking = new() { AutoSize = true };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private bool updating;

    public Q65AstronomicalDataPanel(Context ctx)
    {
        this.ctx = ctx;
        Name = nameof(Q65AstronomicalDataPanel);
        Width = 340; Height = 480;
        AutoScaleMode = AutoScaleMode.Dpi;
        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, AutoSize = true };
        tools.Controls.Add(tracking); tools.Controls.Add(mode);
        Controls.Add(data); Controls.Add(tools);
        mode.SelectedIndexChanged += (_, _) =>
        {
            if (!updating && mode.SelectedIndex >= 0) ctx.Q65ConsolePanel?.SelectDoppler((Q65DopplerMode)mode.SelectedIndex);
        };
        tracking.CheckedChanged += (_, _) =>
        {
            if (!updating) ctx.Q65ConsolePanel?.SetTracking(tracking.Checked);
        };
        UiLocalizationService.Bind(this, Localize);
        timer.Tick += (_, _) => Render();
        timer.Start();
        ctx.Q65AstronomicalDataPanel = this;
        bool released = false;
        void Release()
        {
            if (released) return;
            released = true;
            timer.Stop(); timer.Dispose();
            if (ReferenceEquals(ctx.Q65AstronomicalDataPanel, this)) ctx.Q65AstronomicalDataPanel = null;
        }
        FormClosed += (_, _) => Release();
        Disposed += (_, _) => Release();
        Render();
    }

    private static string T(string key) => UiLocalizationService.Get("Q65." + key);

    private void Localize()
    {
        Text = TabText = T("Astronomy");
        tracking.Text = T("Cat");
        updating = true;
        mode.Items.Clear();
        mode.Items.AddRange(Enum.GetValues<Q65DopplerMode>().Select(v => (object)T("Doppler." + v)).ToArray());
        updating = false;
        Render();
    }

    private void Render()
    {
        var console = ctx.Q65ConsolePanel;
        updating = true;
        tracking.Enabled = mode.Enabled = console?.TrackingEditable == true;
        tracking.Checked = console?.TrackingEnabled == true;
        mode.SelectedIndex = (int)(console?.SelectedDoppler ?? Q65DopplerMode.None);
        updating = false;
        if (console?.AstronomySnapshot is not { } a)
        {
            data.Text = console?.AstronomyError ?? T("NoAstronomy");
            return;
        }
        var lines = new List<string>
        {
            $"Orekit · {a.Utc:yyyy-MM-dd HH:mm:ss} UTC",
            "", T("LocalMoon"),
            UiLocalizationService.Format("Q65.AzEl", a.Local.AzimuthDegrees, a.Local.ElevationDegrees),
            UiLocalizationService.Format("Q65.SelfDop", a.NominalHz * (a.Self.ReceiveRatio - 1)),
            UiLocalizationService.Format("Q65.PathDelay", a.Self.IncomingDelaySeconds),
            UiLocalizationService.Format("Q65.Range", a.Local.RangeMetres / 1000),
            "", T("PeerMoon") + " " + a.PeerGrid
        };
        if (a.Peer is { } peer)
        {
            lines.Add(UiLocalizationService.Format("Q65.AzEl", peer.AzimuthDegrees, peer.ElevationDegrees));
            lines.Add(UiLocalizationService.Format("Q65.DxDop", a.NominalHz * (a.Mutual.ReceiveRatio - 1)));
            lines.Add(UiLocalizationService.Format("Q65.RxTxDelay", a.Mutual.IncomingDelaySeconds, a.Mutual.OutgoingDelaySeconds));
        }
        else lines.Add("—");
        lines.Add(""); lines.Add(T("CommonWindow"));
        if (console.MoonWindow is { } w)
        {
            lines.Add($"{w.StartUtc:MM-dd HH:mm:ss} – {w.EndUtc:MM-dd HH:mm:ss} UTC");
            if (!w.ActualAos || !w.ActualLos) lines.Add(T("WindowClipped"));
        }
        else lines.Add(console.WindowError ?? T("WindowPending"));
        lines.Add(""); lines.Add(T("Sked") + $" {a.NominalHz / 1e6:F6} MHz");
        var rx = ctx.CatControl.Rx; var tx = ctx.CatControl.Tx;
        string F(long value) => value > 0 ? (value / 1e6).ToString("F6") + " MHz" : "—";
        lines.Add("CAT RX " + T("Target") + " " + F(rx?.RequestedRxFrequency ?? 0));
        lines.Add("CAT RX " + T("Readback") + " " + F(rx?.LastReadRxFrequency ?? 0));
        lines.Add("CAT TX " + T("Target") + " " + F(tx?.RequestedTxFrequency ?? 0));
        lines.Add("CAT TX " + T("Readback") + " " + F(tx?.LastReadTxFrequency ?? 0));
        lines.Add(""); lines.Add(T("DataQuality") + " " + a.Local.DataQuality);
        if (a.Peer != null) lines.Add(a.Peer.DataQuality);
        string value = string.Join(Environment.NewLine, lines);
        if (data.Text != value) data.Text = value;
    }
}
