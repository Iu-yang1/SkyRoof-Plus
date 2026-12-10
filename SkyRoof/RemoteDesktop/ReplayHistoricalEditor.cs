using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed class ReplayHistoricalEditor : RemoteLocalizedForm
{
    private readonly ReplayHistoricalDoppler _original;
    private readonly CheckBox _enabled = new() { Text = "Enable historical Doppler", AutoSize = true };
    private readonly CheckBox _corrected = new() { Text = "Recording already Doppler corrected", AutoSize = true };
    private readonly CheckBox _useCenters = new() { Text = "Use recorded center trajectory", AutoSize = true };
    private readonly TextBox _tle1 = new() { Width = 560 };
    private readonly TextBox _tle2 = new() { Width = 560 };
    private readonly NumericUpDown _latitude = Number(-90, 90, 6);
    private readonly NumericUpDown _longitude = Number(-180, 180, 6);
    private readonly NumericUpDown _height = Number(-1000, 100000, 2);
    private readonly NumericUpDown _carrier = Number(0, 100000000000, 1);
    private readonly NumericUpDown _center = Number(0, 100000000000, 1);
    private readonly NumericUpDown _step = Number(.01m, 86400, 2);
    private readonly DataGridView _centers = new() { Width = 560, Height = 100, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    internal ReplayHistoricalDoppler? SelectedCorrection { get; private set; }

    internal ReplayHistoricalEditor(ReplayHistoricalDoppler h, bool enabled)
    {
        _original = h;
        Text = "Historical Doppler"; Width = 760; Height = 640; StartPosition = FormStartPosition.CenterParent;
        _enabled.Checked = enabled; _corrected.Checked = h.AlreadyDopplerCorrected;
        _tle1.Text = h.TleLine1; _tle2.Text = h.TleLine2;
        _latitude.Value = (decimal)h.LatitudeDegrees; _longitude.Value = (decimal)h.LongitudeDegrees;
        _height.Value = (decimal)h.HeightMetres; _carrier.Value = (decimal)h.CarrierHz;
        _center.Value = (decimal)h.CenterHz; _step.Value = (decimal)(h.StepSeconds > 0 ? h.StepSeconds : 1);
        _centers.Columns.Add("sample","Sample index"); _centers.Columns.Add("center","Recording center Hz");
        foreach (var p in h.CenterTrack) _centers.Rows.Add(p.SampleIndex, p.CenterHz);
        _useCenters.Checked = h.CenterTrack.Count > 0;
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true, Padding = new Padding(12) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Add(table, "", _enabled); Add(table, "", _corrected);
        var load = new Button { Text = "Import TLE file", AutoSize = true };
        load.Click += (_, _) => LoadTle();
        Add(table, "Recorded orbit", load); Add(table, "TLE line 1", _tle1); Add(table, "TLE line 2", _tle2);
        Add(table, "Latitude (deg)", _latitude); Add(table, "Longitude (deg)", _longitude); Add(table, "Height (m)", _height);
        Add(table, "Carrier Hz", _carrier); Add(table, "Recording center Hz", _center);
        Add(table, "", _useCenters); Add(table, "Center trajectory", _centers); Add(table, "Step (s)", _step);
        var apply = new Button { Text = "Apply", AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        apply.Click += (_, _) => Apply();
        var bar = new FlowLayoutPanel { AutoSize = true }; bar.Controls.AddRange([apply,cancel]);
        Add(table, "", bar); Controls.Add(table); AcceptButton = apply; CancelButton = cancel;
    }

    private static NumericUpDown Number(decimal min, decimal max, int digits) => new()
    { Minimum = min, Maximum = max, DecimalPlaces = digits, Width = 180, Value = Math.Max(0,min) };

    private static void Add(TableLayoutPanel table, string caption, Control value)
    {
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label { Text = caption, AutoSize = true }, 0, row);
        table.Controls.Add(value, 1, row);
    }

    private void LoadTle()
    {
        using var dialog = new OpenFileDialog { Filter = "Historical TLE|*.tle;*.txt|All files|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var lines = File.ReadAllLines(dialog.FileName);
        _tle1.Text = lines.FirstOrDefault(l => l.StartsWith("1 ", StringComparison.Ordinal)) ?? "";
        _tle2.Text = lines.FirstOrDefault(l => l.StartsWith("2 ", StringComparison.Ordinal)) ?? "";
    }

    private void Apply()
    {
        if (!_enabled.Checked) { SelectedCorrection = null; DialogResult = DialogResult.OK; return; }
        if (_carrier.Value <= 0 || (!_useCenters.Checked && _center.Value <= 0) ||
            (!_corrected.Checked && (!_tle1.Text.StartsWith("1 ", StringComparison.Ordinal) || !_tle2.Text.StartsWith("2 ", StringComparison.Ordinal))))
        { MessageBox.Show(this, RemoteUi.Text("Enter recorded orbit and carrier/center frequencies")); return; }
        var h = _original.Clone();
        h.TleLine1 = _tle1.Text.Trim(); h.TleLine2 = _tle2.Text.Trim();
        h.LatitudeDegrees = (double)_latitude.Value; h.LongitudeDegrees = (double)_longitude.Value;
        h.HeightMetres = (double)_height.Value; h.CarrierHz = (double)_carrier.Value;
        h.CenterHz = (double)_center.Value; h.StepSeconds = (double)_step.Value;
        h.AlreadyDopplerCorrected = _corrected.Checked;
        h.CenterTrack.Clear();
        _centers.EndEdit();
        if (_useCenters.Checked)
        {
            foreach (DataGridViewRow row in _centers.Rows)
            {
                if (row.IsNewRow) continue;
                if (!long.TryParse(Convert.ToString(row.Cells[0].Value), out long sample) || sample < 0 ||
                    !double.TryParse(Convert.ToString(row.Cells[1].Value), out double hz) || !double.IsFinite(hz) || hz <= 0)
                { MessageBox.Show(this, RemoteUi.Text("Enter valid sample and center frequency")); return; }
                h.CenterTrack.Add(new ReplayCenterKnot { SampleIndex = sample, CenterHz = hz });
            }
            if (h.CenterTrack.Count == 0 || h.CenterTrack.Select(p=>p.SampleIndex).Distinct().Count()!=h.CenterTrack.Count)
            { MessageBox.Show(this, RemoteUi.Text("Enter unique center trajectory points")); return; }
            var ordered = h.CenterTrack.OrderBy(p=>p.SampleIndex).ToArray(); h.CenterTrack.Clear(); h.CenterTrack.AddRange(ordered);
        }
        SelectedCorrection = h; DialogResult = DialogResult.OK;
    }
}
