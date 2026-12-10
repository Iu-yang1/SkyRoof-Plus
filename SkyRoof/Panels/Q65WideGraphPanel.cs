using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof;

internal sealed class Q65WideGraphPanel : DockContent
{
    private readonly Context ctx;
    private readonly Q65Waterfall graph = new() { Dock = DockStyle.Fill };
    private readonly NumericUpDown bins = Number(1, 16), start = Number(0, 3900, 100), navg = Number(1, 32), spec = Number(0, 80, 5), contrast = Number(20, 120, 5);
    private readonly ComboBox palette = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 96 };
    private readonly CheckBox flatten = new() { AutoSize = true }, cumulative = new() { AutoSize = true },
        singleClick = new() { AutoSize = true };
    private readonly Dictionary<Label, string> labels = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    private bool loading;
    private DateTimeOffset? lastSpectrum;

    public Q65WideGraphPanel(Context ctx)
    {
        this.ctx = ctx;
        Name = nameof(Q65WideGraphPanel);
        Width = 1060; Height = 320;
        AutoScaleMode = AutoScaleMode.Dpi;
        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        tools.Controls.AddRange([L("Bins"), bins, L("StartHz"), start, L("NAvg"), navg, L("Palette"), palette,
            flatten, L("SpecPct"), spec, L("Contrast"), contrast, cumulative, singleClick]);
        Controls.Add(graph);
        Controls.Add(tools);
        var settings = ctx.Settings.Q65Console;
        bins.Value = Math.Clamp(settings.BinsPerPixel, 1, 16);
        start.Value = Math.Clamp(settings.StartHz, 0, 3900);
        navg.Value = Math.Clamp(settings.SpectrumAverage, 1, 32);
        spec.Value = Math.Clamp(settings.SpectrumPercent, 0, 80);
        contrast.Value = Math.Clamp(settings.WaterfallContrast, 20, 120);
        flatten.Checked = settings.Flatten;
        cumulative.Checked = settings.CumulativeSpectrum;
        singleClick.Checked = settings.SingleClick;
        foreach (var input in new[] { bins, start, navg, spec, contrast }) input.ValueChanged += (_, _) => Apply();
        foreach (var check in new[] { flatten, cumulative, singleClick }) check.CheckedChanged += (_, _) => Apply();
        palette.SelectedIndexChanged += (_, _) => Apply();
        graph.MouseDoubleClick += (_, e) => { if (!ctx.Settings.Q65Console.SingleClick) SelectFrequency(e.X); };
        graph.MouseClick += (_, e) => { if (ctx.Settings.Q65Console.SingleClick && e.Button == MouseButtons.Left) SelectFrequency(e.X); };
        var context = new ContextMenuStrip();
        var rxHere = new ToolStripMenuItem();
        var txHere = new ToolStripMenuItem();
        var bothHere = new ToolStripMenuItem();
        int clickedX = 0;
        graph.MouseDown += (_, e) => { if (e.Button == MouseButtons.Right) clickedX = e.X; };
        rxHere.Click += (_, _) => ctx.Q65ConsolePanel?.SetGraphFrequency(graph.FrequencyAt(clickedX), Keys.None);
        txHere.Click += (_, _) => ctx.Q65ConsolePanel?.SetGraphFrequency(graph.FrequencyAt(clickedX), Keys.Shift);
        bothHere.Click += (_, _) => ctx.Q65ConsolePanel?.SetGraphFrequency(graph.FrequencyAt(clickedX), Keys.Control);
        context.Items.AddRange([rxHere, txHere, bothHere]); graph.ContextMenuStrip = context;
        UiLocalizationService.Bind(this, () => { rxHere.Text = UiLocalizationService.Get("Q65.RxAF"); txHere.Text = UiLocalizationService.Get("Q65.TxAF"); bothHere.Text = UiLocalizationService.Get("Q65.BothAF"); });
        graph.MouseWheel += (_, e) => bins.Value = Math.Clamp(bins.Value - Math.Sign(e.Delta), bins.Minimum, bins.Maximum);
        UiLocalizationService.Bind(this, Localize);
        graph.Configure(settings, cumulative.Checked);
        if (ctx.Q65ConsolePanel is { } panel) ConsumeSpectrum(panel);
        timer.Tick += (_, _) =>
        {
            loading = true; singleClick.Checked = ctx.Settings.Q65Console.SingleClick; loading = false;
            if (ctx.Q65ConsolePanel is { } console)
            {
                ConsumeSpectrum(console);
                graph.SetMarkers(console.RxFrequency, console.TxFrequency, console.FrequencyTolerance, console.OccupiedBandwidth);
            }
        };
        timer.Start();
        ctx.Q65WideGraphPanel = this;
        bool released = false;
        void Release()
        {
            if (released) return;
            released = true;
            timer.Stop(); timer.Dispose();
            if (ReferenceEquals(ctx.Q65WideGraphPanel, this)) ctx.Q65WideGraphPanel = null;
        }
        FormClosed += (_, _) => Release();
        Disposed += (_, _) => Release();
    }

    private static NumericUpDown Number(int min, int max, int increment = 1) =>
        new() { Minimum = min, Maximum = max, Increment = increment, Width = 62 };

    private Label L(string key)
    {
        var label = new Label { AutoSize = true, Margin = new Padding(3, 7, 3, 0) };
        labels.Add(label, key);
        return label;
    }

    private void Localize()
    {
        string T(string key) => UiLocalizationService.Get("Q65." + key);
        Text = TabText = T("WideGraph");
        foreach (var pair in labels) pair.Key.Text = T(pair.Value);
        flatten.Text = T("Flatten"); cumulative.Text = T("Cumulative"); singleClick.Text = T("SingleClick");
        loading = true;
        palette.Items.Clear(); palette.Items.AddRange([T("PaletteClassic"), T("PaletteGray"), T("PaletteWarm")]);
        palette.SelectedIndex = Math.Clamp(ctx.Settings.Q65Console.Palette, 0, 2);
        loading = false;
    }

    private void Apply()
    {
        if (loading) return;
        var s = ctx.Settings.Q65Console;
        s.BinsPerPixel = (int)bins.Value; s.StartHz = (int)start.Value;
        s.SpectrumAverage = (int)navg.Value; s.SpectrumPercent = (int)spec.Value; s.WaterfallContrast = (int)contrast.Value;
        s.Flatten = flatten.Checked; s.CumulativeSpectrum = cumulative.Checked; s.SingleClick = singleClick.Checked;
        if (palette.SelectedIndex >= 0) s.Palette = palette.SelectedIndex;
        graph.Configure(s, cumulative.Checked);
    }

    private void SelectFrequency(int x) => ctx.Q65ConsolePanel?.SetGraphFrequency(graph.FrequencyAt(x), ModifierKeys);
    private void ConsumeSpectrum(Q65ConsolePanel panel)
    {
        foreach (var frame in panel.SpectrumAfter(lastSpectrum))
        {
            graph.Push(frame);
            lastSpectrum = frame.Utc;
        }
    }
    internal void HighlightDecode(DateTimeOffset utc, int seconds, float hz, string message) => graph.HighlightDecode(utc, seconds, hz, message);
}
