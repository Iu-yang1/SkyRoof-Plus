using SkyRoof.Remote.Dsp;
using System.Globalization;
using VE3NEA;

namespace SkyRoof;

internal sealed partial class Q65ConsolePanel
{
    private void ApplyMessageTheme()
    {
        lastTheme = Theme.Mode;
        var nextFont = new Font(Font.FontFamily, Math.Clamp(ctx.Settings.Q65Console.MessageFontSize, 7, 24));
        var oldFont = messageFont;
        messageFont = nextFont;
        foreach (var grid in new[] { decoded, rxMessages })
        {
            grid.BackgroundColor = Theme.SpectrumBackground;
            grid.DefaultCellStyle.BackColor = Theme.SpectrumBackground;
            grid.DefaultCellStyle.ForeColor = Theme.SpectrumText;
            grid.DefaultCellStyle.Font = messageFont;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.QsoCard;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.SpectrumText;
            grid.EnableHeadersVisualStyles = false;
            foreach (DataGridViewRow row in grid.Rows)
                ColorRow(row, row.Tag switch { DecodeEntry decode => decode.Row.Text, TransmissionEntry tx => tx.Text, _ => "" },
                    row.Tag is TransmissionEntry);
        }
        oldFont?.Dispose();
    }

    private void ColorRow(DataGridViewRow row, string text, bool transmit)
    {
        var s = ctx.Settings.Q65Console;
        bool cq = text.StartsWith("CQ ", StringComparison.Ordinal);
        string own = ctx.Settings.User.Call.Trim().ToUpperInvariant();
        bool directed = own.Length != 0 && text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(own);
        int custom = transmit ? s.TxColorArgb : cq ? s.CqColorArgb : directed ? s.DirectedColorArgb : 0;
        Color background = custom != 0 ? Color.FromArgb(custom) :
            transmit ? Theme.QsoCard : cq ? Theme.VhfTint : directed ? Theme.UhfTint : Theme.SpectrumBackground;
        row.DefaultCellStyle.BackColor = background;
        row.DefaultCellStyle.ForeColor = background.GetBrightness() > .5f ? Color.Black : Color.White;
    }

    private void EditMessagePreferences()
    {
        var settings = ctx.Settings.Q65Console;
        using var form = new Form { Text = T("Preferences"), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false, MaximizeBox = false };
        var controls = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12) };
        var single = new CheckBox { Text = T("SingleClick"), Checked = settings.SingleClick, AutoSize = true };
        var enable = new CheckBox { Text = T("AutoEnableOnSelect"), Checked = settings.AutoEnableOnSelect, AutoSize = true };
        var save = new CheckBox { Text = T("ArchiveMessages"), Checked = settings.SaveMessages, AutoSize = true };
        var emeLog = new CheckBox { Text = T("LogEme"), Checked = settings.LogEme, AutoSize = true };
        var size = new NumericUpDown { Minimum = 7, Maximum = 24, Value = (decimal)Math.Clamp(settings.MessageFontSize, 7, 24) };
        int cq = settings.CqColorArgb, directed = settings.DirectedColorArgb, tx = settings.TxColorArgb;
        Button Choose(string key, Func<int> get, Action<int> set)
        {
            var b = new Button { Text = T(key), AutoSize = true };
            b.Click += (_, _) =>
            {
                using var picker = new ColorDialog { Color = get() == 0 ? Theme.QsoCard : Color.FromArgb(get()) };
                if (picker.ShowDialog(form) == DialogResult.OK) set(picker.Color.ToArgb());
            };
            return b;
        }
        var reset = new Button { Text = T("DefaultColors"), AutoSize = true };
        reset.Click += (_, _) => { cq = directed = tx = 0; };
        var ok = new Button { Text = T("Apply"), AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = T("Cancel"), AutoSize = true, DialogResult = DialogResult.Cancel };
        controls.Controls.AddRange([single, enable, save, emeLog, Row(new Label { Text = T("MessageFont"), AutoSize = true }, size),
            Choose("CqColor", () => cq, v => cq = v), Choose("DirectedColor", () => directed, v => directed = v),
            Choose("TxColor", () => tx, v => tx = v), reset, Row(ok, cancel)]);
        form.Controls.Add(controls); form.AcceptButton = ok; form.CancelButton = cancel;
        if (form.ShowDialog(this) != DialogResult.OK) return;
        settings.SingleClick = single.Checked; settings.AutoEnableOnSelect = enable.Checked;
        settings.SaveMessages = save.Checked; settings.LogEme = emeLog.Checked;
        settings.MessageFontSize = (float)size.Value; settings.CqColorArgb = cq; settings.DirectedColorArgb = directed; settings.TxColorArgb = tx;
        ApplyMessageTheme(); SavePreferences();
    }

    private IEnumerable<string> DecodeLines()
    {
        // RX pane mirrors received rows; export only the canonical activity
        // rows and locally transmitted messages, not the mirrored duplicates.
        var rows = decoded.Rows.Cast<DataGridViewRow>()
            .Concat(rxMessages.Rows.Cast<DataGridViewRow>().Where(row => row.Tag is TransmissionEntry))
            .OrderBy(row => row.Tag switch { DecodeEntry decode => decode.Utc, TransmissionEntry tx => tx.Utc, _ => DateTimeOffset.MinValue });
        foreach (var row in rows)
            yield return (row.Tag is DecodeEntry { Row.Averaged: true } ? "AVG" : "RX/TX") + "\t" +
                string.Join("\t", row.Cells.Cast<DataGridViewCell>().Take(6).Select(c => c.Value?.ToString() ?? ""));
    }

    private void SaveDecodes()
    {
        using var dialog = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", FileName = $"Q65-{DateTime.UtcNow:yyyyMMdd-HHmmss}.txt" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { File.WriteAllLines(dialog.FileName, DecodeLines()); }
        catch (IOException ex) { SetRxStatus(new("RxError", ex.Message)); }
        catch (UnauthorizedAccessException ex) { SetRxStatus(new("RxError", ex.Message)); }
    }

    private void ArchiveMessage(DateTimeOffset utc, string origin, float hz, string text)
    {
        if (!ctx.Settings.Q65Console.SaveMessages) return;
        try
        {
            string path = Path.Combine(Utils.GetUserDataFolder(), "Q65");
            Directory.CreateDirectory(path);
            File.AppendAllText(Path.Combine(path, utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".txt"),
                $"{utc:O}\t{origin}\t{hz.ToString("F1", CultureInfo.InvariantCulture)}\t{text}{Environment.NewLine}");
        }
        catch (IOException ex) { SetRxStatus(new("RxError", ex.Message)); }
        catch (UnauthorizedAccessException ex) { SetRxStatus(new("RxError", ex.Message)); }
    }

    private void Localize()
    {
        Text = TabText = T("Title");
        LocalizeDoppler(SelectedDoppler);
        foreach (var pair in localized) pair.Key.Text = T(pair.Value);
        foreach (var pair in localizedItems) pair.Key.Text = T(pair.Value);
        foreach (var grid in new[] { decoded, rxMessages })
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
