using SkyRoof.Remote.Dsp;
using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof;

internal sealed partial class Q65ConsolePanel
{
    private readonly Dictionary<Control, string> localized = new();
    private readonly Dictionary<ToolStripItem, string> localizedItems = new();
    private readonly TextBox[] txMessages = new TextBox[6];
    private readonly RadioButton[] nextTx = new RadioButton[6];
    private readonly ProgressBar timeBar = new() { Dock = DockStyle.Fill };
    private readonly Label utcClock = new() { AutoSize = true };
    private readonly Label audioLevel = new() { AutoSize = true };
    private readonly Label bandLabel = new() { AutoSize = true };
    private Font? messageFont;
    private ThemeMode? lastTheme;
    private readonly Label sendingMessage = new() { AutoSize = true };
    private readonly ComboBox period = Choice(76);
    private readonly ComboBox submode = Choice(56);
    private bool selectingMode, localizingDoppler;
    private double? callDxDial;
    private readonly ComboBox dopplerMode = Choice(205);
    private sealed record DopplerChoice(Q65DopplerMode Mode, string Label);
    internal Q65DopplerMode SelectedDoppler => (dopplerMode.SelectedItem as DopplerChoice)?.Mode ?? Q65DopplerMode.None;
    internal bool TrackingEnabled => q65Cat.Checked;
    internal bool TrackingEditable => !session.State.TransmissionActive;
    internal Q65AstronomySnapshot? AstronomySnapshot { get; private set; }
    internal SkyRoof.Orbit.Contracts.OrbitPass? MoonWindow { get; private set; }
    internal string? AstronomyError { get; private set; }
    internal string? WindowError { get; private set; }
    internal void SetTracking(bool enabled) { if (TrackingEditable) q65Cat.Checked = enabled; }
    internal void SelectDoppler(Q65DopplerMode value)
    {
        if (!TrackingEditable) return;
        var choice = dopplerMode.Items.OfType<DopplerChoice>().FirstOrDefault(c => c.Mode == value);
        if (choice != null) dopplerMode.SelectedItem = choice;
    }
    private static string T(string key) => UiLocalizationService.Get("Q65." + key);
    internal string AstronomyText => astro.Text;
    internal int RxFrequency => (int)rxHz.Value;
    internal int TxFrequency => (int)txHz.Value;
    internal int FrequencyTolerance => (int)tolerance.Value;
    internal Q65SpectrumFrame[] SpectrumAfter(DateTimeOffset? after) => session.SpectrumHistory(after);
    internal float OccupiedBandwidth { get; private set; }

    private void NameControl(Control control, string key)
    {
        localized.Add(control, key);
        control.Text = T(key);
    }

    private Label L(string key)
    {
        var label = Caption(T(key));
        localized.Add(label, key);
        return label;
    }

    private Button B(string key, Action action)
    {
        var button = new Button { AutoSize = true };
        NameControl(button, key);
        button.Click += (_, _) => action();
        return button;
    }

    private ToolStripMenuItem Menu(string key, Action? action = null)
    {
        var item = new ToolStripMenuItem(T(key));
        localizedItems.Add(item, key);
        if (action != null) item.Click += (_, _) => action();
        return item;
    }

    private void BuildLayout()
    {
        NameControl(start, "Monitor"); NameControl(stopRx, "Stop");
        NameControl(send, "EnableTx"); NameControl(halt, "HaltTx");
        NameControl(auto, "AutoSeq"); NameControl(odd, "Odd");
        NameControl(eme, "Eme"); NameControl(q65Cat, "Cat");
        dopplerMode.DisplayMember = nameof(DopplerChoice.Label);
        LocalizeDoppler(Q65DopplerMode.None);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(4) };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        layout.Controls.Add(BuildMenu(), 0, 0);
        layout.Controls.Add(BuildDecodeGrids(), 0, 1);
        layout.Controls.Add(BuildOperatorActions(), 0, 2);
        layout.Controls.Add(BuildControlDeck(), 0, 3);
        layout.Controls.Add(BuildStatus(), 0, 4);
        Controls.Add(layout);
        ApplyMessageTheme();
        Disposed += (_, _) => messageFont?.Dispose();
    }

    private MenuStrip BuildMenu()
    {
        var menu = new MenuStrip { Dock = DockStyle.Fill };
        var file = Menu("File"); file.DropDownItems.Add(Menu("LogQso", ShowLogQso)); file.DropDownItems.Add(Menu("Close", Close));
        var view = Menu("View");
        view.DropDownItems.Add(Menu("WideGraph", OpenWideGraph));
        view.DropDownItems.Add(Menu("Astronomy", OpenAstronomy));
        var config = Menu("Configuration");
        config.DropDownItems.Add(Menu("Save", SavePreferences));
        var save = Menu("SaveMenu"); save.DropDownItems.Add(Menu("SaveDecodes", SaveDecodes));
        var tools = Menu("Tools"); tools.DropDownItems.Add(Menu("Preferences", EditMessagePreferences));
        var help = Menu("Help"); help.DropDownItems.Add(Menu("OperationHelp", () => MessageBox.Show(this, T("OperationHelpText"), T("Title"))));
        var decode = Menu("Decode");
        decode.DropDownItems.Add(Menu("Erase", EraseDecodes));
        decode.DropDownItems.Add(Menu("ClearAvg", ClearAverage));
        var retry = Menu("Decode"); retry.Click += async (_, _) => await RedecodeAsync();
        decode.DropDownItems.Add(retry);
        menu.Items.AddRange([file, config, view, decode, save, tools, help]);
        return menu;
    }

    private TableLayoutPanel BuildDecodeGrids()
    {
        var grids = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        grids.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grids.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grids.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grids.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grids.Controls.Add(L("Single"), 0, 0); grids.Controls.Add(L("Average"), 1, 0);
        foreach (var grid in new[] { decoded, averaged })
        {
            foreach (string key in new[] { "UTC", "SNR", "DT", "AF", "AP", "Message" })
                grid.Columns.Add(key, T(key));
            grid.Columns[5].FillWeight = 300;
            grid.BackgroundColor = SystemColors.Window;
            grid.DefaultCellStyle.BackColor = SystemColors.Window;
            grid.DefaultCellStyle.ForeColor = SystemColors.WindowText;
            grid.CellDoubleClick += (_, e) => { if (!ctx.Settings.Q65Console.SingleClick) SelectDecode(grid, e.RowIndex); };
            var contextMenu = new ContextMenuStrip();
            contextMenu.Items.Add(Menu("SelectMessage", () => { if (grid.CurrentRow != null) SelectDecode(grid, grid.CurrentRow.Index); }));
            contextMenu.Items.Add(Menu("CopyMessage", () => { if (grid.CurrentRow?.Cells[5].Value is string text && text.Length != 0) Clipboard.SetText(text); }));
            contextMenu.Items.Add(Menu("Erase", grid.Rows.Clear));
            grid.ContextMenuStrip = contextMenu;
            grid.CellMouseDown += (_, e) => { if (e.Button == MouseButtons.Right && e.RowIndex >= 0) grid.CurrentCell = grid.Rows[e.RowIndex].Cells[5]; };
            grid.CellClick += (_, e) => { if (ctx.Settings.Q65Console.SingleClick) SelectDecode(grid, e.RowIndex); };
        }
        grids.Controls.Add(decoded, 0, 1); grids.Controls.Add(averaged, 1, 1);
        return grids;
    }

    private FlowLayoutPanel BuildOperatorActions()
    {
        var retryButton = B("Decode", () => { }); retryButton.Click += async (_, _) => await RedecodeAsync();
        var tuneButton = B("Tune", () => { }); tuneButton.Click += async (_, _) => await SendAsync(tune: true);
        return Row(start, stopRx, B("Erase", EraseDecodes), B("ClearAvg", ClearAverage), retryButton, send, halt,
            B("LogQso", ShowLogQso), B("WideGraph", OpenWideGraph), B("Astronomy", OpenAstronomy), tuneButton);
    }

    private TableLayoutPanel BuildControlDeck()
    {
        var deck = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        deck.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        deck.Controls.Add(BuildStationControls(), 0, 0);
        deck.Controls.Add(BuildModeControls(), 1, 0);
        deck.Controls.Add(BuildMessageControls(), 2, 0);
        return deck;
    }

    private FlowLayoutPanel BuildStationControls()
    {
        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        left.Controls.Add(Row(L("Dial"), rfMHz, bandLabel));
        left.Controls.Add(Row(L("DXCall"), dxCall));
        left.Controls.Add(Row(L("DXGrid"), dxGrid));
        left.Controls.Add(Row(L("RxDevice"), rxDevice));
        left.Controls.Add(Row(L("TxDevice"), txDevice));
        left.Controls.Add(Row(q65Cat));
        left.Controls.Add(Row(dopplerMode));
        left.Controls.Add(Row(utcClock));
        return left;
    }

    private FlowLayoutPanel BuildModeControls()
    {
        var middle = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        period.Items.AddRange(Q65Codec.Submodes.Select(x => x[..^1]).Distinct().Cast<object>().ToArray());
        period.SelectedIndexChanged += (_, _) => SelectPeriod();
        submode.SelectedIndexChanged += (_, _) => { if (!selectingMode && submode.SelectedItem != null) mode.SelectedItem = period.Text + submode.Text; };
        mode.SelectedIndexChanged += (_, _) => UpdateModeSelectors();
        UpdateModeSelectors();
        middle.Controls.Add(Row(L("RxAF"), rxHz, L("TxAF"), txHz));
        middle.Controls.Add(Row(L("Tolerance"), tolerance, L("Report"), report));
        middle.Controls.Add(Row(L("Period"), period, L("Submode"), submode));
        middle.Controls.Add(Row(ap, avg, eme));
        middle.Controls.Add(Row(L("Drift"), drift, L("Attempts"), attempts));
        middle.Controls.Add(Row(L("Gain"), gain, L("Delay"), delay));
        middle.Controls.Add(Row(odd, auto));
        return middle;
    }

    private TableLayoutPanel BuildMessageControls()
    {
        var right = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2 };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var generate = B("Generate", GenerateMessages);
        right.Controls.Add(generate, 0, 0); right.SetColumnSpan(generate, 2);
        for (int n = 0; n < 6; n++)
        {
            int index = n;
            nextTx[n] = new RadioButton { AutoSize = true, Text = "Tx" + (n + 1) };
            txMessages[n] = new TextBox { Dock = DockStyle.Fill };
            right.Controls.Add(nextTx[n], 0, n + 1); right.Controls.Add(txMessages[n], 1, n + 1);
            nextTx[n].CheckedChanged += (_, _) => { if (nextTx[index].Checked) message.Text = txMessages[index].Text; };
            nextTx[n].Click += (_, _) => { if (session.State.AutomaticExchangeActive) auto.Checked = false; };
            txMessages[n].TextChanged += (_, _) => { if (nextTx[index].Checked) message.Text = txMessages[index].Text; };
        }
        nextTx[5].Checked = true;
        right.Controls.Add(L("NextTx"), 0, 7);
        message.Dock = DockStyle.Fill;
        message.TextChanged += (_, _) => { if (!updatingMessage && session.State.AutomaticExchangeActive) auto.Checked = false; };
        right.Controls.Add(message, 1, 7);
        return right;
    }

    private TableLayoutPanel BuildStatus()
    {
        var status = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
        status.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        status.Controls.Add(Row(rxStatus, txStatus, sendingMessage), 0, 0);
        status.Controls.Add(timeBar, 1, 0);
        status.Controls.Add(audioLevel, 0, 1);
        status.SetColumnSpan(audioLevel, 2);
        return status;
    }

    private void SelectPeriod()
    {
        if (selectingMode || period.SelectedItem == null) return;
        selectingMode = true;
        string[] values = Q65Codec.Submodes.Where(x => x[..^1] == period.Text).Select(x => x[^1..]).ToArray();
        string previous = submode.Text;
        submode.Items.Clear(); submode.Items.AddRange(values.Cast<object>().ToArray());
        submode.SelectedItem = values.Contains(previous) ? previous : values[0];
        selectingMode = false;
        mode.SelectedItem = period.Text + submode.Text;
    }

    private void UpdateModeSelectors()
    {
        if (selectingMode || mode.SelectedItem is not string value) return;
        selectingMode = true;
        period.SelectedItem = value[..^1];
        submode.Items.Clear();
        submode.Items.AddRange(Q65Codec.Submodes.Where(x => x[..^1] == period.Text).Select(x => (object)x[^1..]).ToArray());
        submode.SelectedItem = value[^1..];
        selectingMode = false;
        try { OccupiedBandwidth = 64 * Geometry().ToneSpacing; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or InvalidDataException)
        {
            OccupiedBandwidth = 0;
            SetRxStatus(new("RxError", ex.Message));
        }
    }

    private readonly string[] generatedMessages = new string[6];

    private void GenerateMessages() => RefreshGeneratedMessages(reset: true);

    private void RefreshGeneratedMessages(bool reset = false)
    {
        string own = ctx.Settings.User.Call.Trim().ToUpperInvariant();
        string peer = dxCall.Text.Trim().ToUpperInvariant();
        string grid = ctx.Settings.User.Square.Trim().ToUpperInvariant();
        grid = grid[..Math.Min(4, grid.Length)];
        string snr = ((int)report.Value).ToString("+00;-00;+00", System.Globalization.CultureInfo.InvariantCulture);
        string[] texts = [ $"{peer} {own} {grid}", $"{peer} {own} {snr}", $"{peer} {own} R{snr}", $"{peer} {own} RR73", $"{peer} {own} 73", $"CQ {own} {grid}" ];
        bool wasUpdating = updatingMessage;
        updatingMessage = true;
        try
        {
            foreach (var (text, index) in texts.Select((value, index) => (value.Trim(), index)))
            {
                if (reset || txMessages[index].Text == (generatedMessages[index] ?? ""))
                    txMessages[index].Text = text;
                generatedMessages[index] = text;
            }
        }
        finally { updatingMessage = wasUpdating; }
    }

    private void RecordTransmission(long slot, int seconds, string text, float hz)
    {
        if (closed) return;
        int n = decoded.Rows.Add(DateTimeOffset.FromUnixTimeSeconds(slot * seconds).ToString("HH:mm:ss"),
            "TX", "", hz.ToString("F1"), "", text);
        ColorRow(decoded.Rows[n], "", true);
        ArchiveMessage(DateTimeOffset.FromUnixTimeSeconds(slot * seconds), "TX", hz, text);
        while (decoded.Rows.Count > 1000) decoded.Rows.RemoveAt(0);
    }

    private void EraseDecodes() { decoded.Rows.Clear(); averaged.Rows.Clear(); }
    private void ClearAverage() { session.Receiver?.ClearAverage(); averaged.Rows.Clear(); }

    private sealed record DecodeEntry(DateTimeOffset Utc, int Seconds, Q65Decode Row);

    private void AddDecode(DataGridView grid, DateTimeOffset utc, int seconds, Q65Decode row)
    {
        int index = grid.Rows.Add(utc.ToString("HH:mm:ss"), row.SnrDb.ToString("F1"), row.DtSeconds.ToString("F2"),
            row.FrequencyHz.ToString("F1"), row.ApUsed switch { true => row.ApType == 0 ? "AP" : "AP" + row.ApType, false => "BP", _ => "—" }, row.Text);
        grid.Rows[index].Tag = new DecodeEntry(utc, seconds, row);
        ColorRow(grid.Rows[index], row.Text, false);
        grid.Rows[index].Cells[4].ToolTipText = row.ApUsed switch
        {
            true => row.ApType == 0 ? T("ApUsedUnknownSubtype") : row.ApType.ToString(),
            false => T("BlindDecode"),
            _ => T("ApUnavailable")
        };
        if (row.SyncScore.HasValue || row.SyncCv.HasValue)
            grid.Rows[index].Cells[5].ToolTipText = $"Sync score: {row.SyncScore?.ToString("F3") ?? "—"}; CV: {row.SyncCv?.ToString("F3") ?? "—"}";
        ArchiveMessage(utc, row.Averaged ? "AVG" : "RX", row.FrequencyHz, row.Text);
        while (grid.Rows.Count > 1000) grid.Rows.RemoveAt(0);
        grid.FirstDisplayedScrollingRowIndex = grid.Rows.Count - 1;
    }

    private void SelectDecode(DataGridView grid, int index)
    {
        if (index < 0 || grid.Rows[index].Tag is not DecodeEntry entry) return;
        var row = entry.Row;
        ctx.Q65WideGraphPanel?.HighlightDecode(entry.Utc, entry.Seconds, row.FrequencyHz, row.Text);
        var fields = row.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 2) return;
        string own = ctx.Settings.User.Call.Trim().ToUpperInvariant();
        string peer = fields[0] == "CQ" || fields[0] == own ? fields[1] : fields[0];
        if (peer == own || peer.Contains('<') || peer.Contains('?')) return;
        bool samePeer = string.Equals(dxCall.Text.Trim(), peer, StringComparison.OrdinalIgnoreCase);
        if (session.State.TransmissionActive && !samePeer) return;
        dxCall.Text = peer;
        if (fields[0] == "CQ" && fields.Length >= 3 && System.Text.RegularExpressions.Regex.IsMatch(fields[^1], "^[A-R]{2}[0-9]{2}$"))
            dxGrid.Text = fields[^1];
        else if (!samePeer) dxGrid.Clear();
        rxHz.Value = Math.Clamp((decimal)row.FrequencyHz, rxHz.Minimum, rxHz.Maximum);
        report.Value = Math.Clamp((decimal)Math.Round(row.SnrDb), report.Minimum, report.Maximum);
        if (session.State.AutomaticExchangeActive) auto.Checked = false;
        RefreshGeneratedMessages();
        nextTx[0].Checked = true;
        message.Text = txMessages[0].Text;
        if (ctx.Settings.Q65Console.AutoEnableOnSelect && !session.State.TransmissionActive) _ = SendAsync(automatic: auto.Checked);
    }

    internal void SetGraphFrequency(int hz, Keys modifiers)
    {
        if ((modifiers & Keys.Shift) != 0 || (modifiers & Keys.Control) != 0)
            txHz.Value = Math.Clamp(hz, (int)txHz.Minimum, (int)txHz.Maximum);
        if ((modifiers & Keys.Shift) == 0 || (modifiers & Keys.Control) != 0)
            rxHz.Value = Math.Clamp(hz, (int)rxHz.Minimum, (int)rxHz.Maximum);
    }

    private void OpenWideGraph()
    {
        if (ctx.Q65WideGraphPanel == null)
            ctx.Presentation.ShowFloatingPanel(new Q65WideGraphPanel(ctx));
        else ctx.Q65WideGraphPanel?.Activate();
    }

    private void OpenAstronomy()
    {
        if (ctx.Q65AstronomicalDataPanel == null)
            ctx.Presentation.ShowFloatingPanel(new Q65AstronomicalDataPanel(ctx));
        else ctx.Q65AstronomicalDataPanel?.Activate();
    }

    private void UpdateTimeBar()
    {
        var utc = DateTimeOffset.UtcNow;
        int seconds = int.TryParse(period.Text, out int value) ? value : 60;
        if (lastTheme != Theme.Mode) ApplyMessageTheme();
        bandLabel.Text = Q65LogBand.FromHz((long)(rfMHz.Value * 1_000_000));
        timeBar.Maximum = seconds;
        int progress = (int)(utc.ToUnixTimeSeconds() % seconds);
        timeBar.Value = progress;
        utcClock.Text = $"{utc:HH:mm:ss} UTC · {progress}/{seconds} s · −{seconds - progress} s" + (armedUtc is { } target ? $" · TX {target:HH:mm:ss}" : "");
    }

    private void Localize()
    {
        Text = TabText = T("Title");
        LocalizeDoppler(SelectedDoppler);
        foreach (var pair in localized) pair.Key.Text = T(pair.Value);
        foreach (var pair in localizedItems) pair.Key.Text = T(pair.Value);
        foreach (var grid in new[] { decoded, averaged })
            foreach (DataGridViewColumn column in grid.Columns) column.HeaderText = T(column.Name);
        rxStatus.Text = currentRxStatus.Format();
        txStatus.Text = currentTxStatus.Format();
        send.Text = T(session.State.TransmissionActive ? "HaltTx" : "EnableTx");
    }

    private void LocalizeDoppler(Q65DopplerMode selected)
    {
        localizingDoppler = true;
        dopplerMode.Items.Clear();
        dopplerMode.Items.AddRange(Enum.GetValues<Q65DopplerMode>().Select(m => (object)new DopplerChoice(m, T("Doppler." + m))).ToArray());
        dopplerMode.SelectedIndex = (int)selected;
        localizingDoppler = false;
    }

    private void RestorePreferences()
    {
        var s = ctx.Settings.Q65Console;
        LocalizeDoppler(Enum.IsDefined(s.DopplerMode) ? s.DopplerMode : Q65DopplerMode.None);
        mode.SelectedItem = Q65Codec.Submodes.Contains(s.Submode) ? s.Submode : "60B";
        void SelectDevice(ComboBox box, string id)
        {
            var device = box.Items.OfType<DeviceChoice>().FirstOrDefault(d => d.Id == id);
            if (device != null) box.SelectedItem = device;
        }
        SelectDevice(rxDevice, s.RxDevice); SelectDevice(txDevice, s.TxDevice);
        void Set(NumericUpDown control, decimal value) => control.Value = Math.Clamp(value, control.Minimum, control.Maximum);
        Set(rxHz, s.RxHz); Set(txHz, s.TxHz); Set(tolerance, s.Tolerance); Set(rfMHz, s.DialMHz);
        Set(gain, s.Gain); Set(delay, s.Delay); Set(drift, s.Drift); Set(report, s.Report); Set(attempts, s.Attempts);
        avg.Checked = s.Average; ap.Checked = s.Ap; eme.Checked = s.Eme; odd.Checked = s.Odd; auto.Checked = s.AutoSequence;
    }

    private void SavePreferences()
    {
        var s = ctx.Settings.Q65Console;
        s.Submode = mode.Text;
        s.DopplerMode = SelectedDoppler;
        s.RxDevice = (rxDevice.SelectedItem as DeviceChoice)?.Id ?? "";
        s.TxDevice = (txDevice.SelectedItem as DeviceChoice)?.Id ?? "";
        s.RxHz = (int)rxHz.Value; s.TxHz = (int)txHz.Value; s.Tolerance = (int)tolerance.Value;
        s.DialMHz = rfMHz.Value; s.Gain = (int)gain.Value; s.Delay = (int)delay.Value;
        s.Drift = (int)drift.Value; s.Report = (int)report.Value; s.Attempts = (int)attempts.Value;
        s.Average = avg.Checked; s.Ap = ap.Checked; s.Eme = eme.Checked; s.Odd = odd.Checked; s.AutoSequence = auto.Checked;
    }
}
