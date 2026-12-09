using System.Globalization;
using System.Text.Json;
using Google.Protobuf;
using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private readonly CheckBox _autoTune = new() { Text = "Automatic tuning", Checked = true, AutoSize = true };
    private bool _resettingTune;
    private ReplayHistoricalDoppler? _historicalConfig;
    private readonly List<ReplayFrequencyKnot> _frequencyKnots = [];
    private readonly Label _correctionSummary = new() { AutoSize = true };

    private void RefreshCorrectionSummary()
    {
        _correctionSummary.Text = _historicalConfig is not null ? "Historical Doppler enabled" :
            _frequencyKnots.Count > 0 ? $"{_frequencyKnots.Count} trajectory points" : "No historical correction";
        RefreshCommands();
    }

    private Task ImportProfileAsync()
    {
        using var dialog = new OpenFileDialog { Filter = "Decoder profile|*.json|All files|*.*" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            SetProfile(JsonParser.Default.Parse<TelemetryRxConfiguration>(File.ReadAllText(dialog.FileName)), clearCatalog: true);
        return Task.CompletedTask;
    }

    private Task ExportProfileAsync()
    {
        using var dialog = new SaveFileDialog { Filter = "Decoder profile|*.json", FileName = "decoder-profile.json" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            File.WriteAllText(dialog.FileName, JsonFormatter.Default.Format(CurrentProfile()));
        return Task.CompletedTask;
    }

    private Task EditHistoricalAsync()
    {
        var h = _historicalConfig?.Clone() ?? new ReplayHistoricalDoppler { CarrierHz = CurrentProfile().DownlinkHz, StepSeconds = 1 };
        if (h.CenterHz == 0 && _info is { } info && !string.IsNullOrWhiteSpace(info.MetadataJson))
        {
            using var doc = JsonDocument.Parse(info.MetadataJson);
            if (doc.RootElement.TryGetProperty("captures", out var captures) && captures.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in captures.EnumerateArray())
                    if (item.TryGetProperty("centerHz", out var center) && center.ValueKind == JsonValueKind.Number &&
                        center.TryGetDouble(out double hz) && item.GetProperty("sampleStart").TryGetInt64(out long sample))
                        h.CenterTrack.Add(new ReplayCenterKnot { CenterHz = hz, SampleIndex = sample });
                if (h.CenterTrack.Count > 0) h.CenterHz = h.CenterTrack[0].CenterHz;
            }
        }
        using var editor = new ReplayHistoricalEditor(h, _historicalConfig is not null);
        if (editor.ShowDialog(this) == DialogResult.OK)
        {
            _historicalConfig = editor.SelectedCorrection;
            if (_historicalConfig is not null)
            {
                _frequencyKnots.Clear();
                _offset.Value = 0;
                _autoTune.Checked = false;
            }
            RefreshCorrectionSummary();
        }
        return Task.CompletedTask;
    }

    private Task EditTrajectoryAsync()
    {
        using var editor = new ReplayTrajectoryEditor(_frequencyKnots, _info?.SampleRate ?? (int)_rate.Value,
            _info is { SampleRate: > 0 } info ? info.SampleCount / (double)info.SampleRate : null);
        if (editor.ShowDialog(this) == DialogResult.OK)
        {
            _frequencyKnots.Clear();
            _frequencyKnots.AddRange(editor.Points);
            if (_frequencyKnots.Count > 0)
            {
                _historicalConfig = null;
                _autoTune.Checked = false;
            }
            RefreshCorrectionSummary();
        }
        return Task.CompletedTask;
    }
}

internal sealed class ReplayTrajectoryEditor : RemoteLocalizedForm
{
    private readonly DataGridView _grid = new() { Dock = DockStyle.Fill, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    private readonly int _rate;
    private readonly ReplayBufferedPlot _plot = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(16, 23, 32) };
    private readonly NumericUpDown _span = new() { Minimum = 1, Maximum = 1_000_000_000, Value = 60, Width = 105 };
    private readonly NumericUpDown _hzSpan = new() { Minimum = 1, Maximum = 1_000_000_000, Value = 2000, Width = 105 };
    private DataGridViewRow? _dragged;
    internal List<ReplayFrequencyKnot> Points { get; } = [];

    internal ReplayTrajectoryEditor(IEnumerable<ReplayFrequencyKnot> points, int rate, double? duration = null)
    {
        _rate = rate;
        Text = "Frequency trajectory"; Width = 900; Height = 620; StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(500, 360);
        _grid.Columns.Add("time", "Time (s)"); _grid.Columns.Add("offset", "Offset Hz");
        foreach (var p in points) _grid.Rows.Add(p.SampleIndex / (double)rate, p.OffsetHz);
        var existing = ReadNodes().ToArray();
        _span.Value = Math.Clamp((decimal)Math.Ceiling(duration ?? Math.Max(60, existing.Select(n => n.Time).DefaultIfEmpty(0).Max())), _span.Minimum, _span.Maximum);
        _hzSpan.Value = Math.Clamp((decimal)Math.Ceiling(Math.Max(2000, existing.Select(n => Math.Abs(n.Hz)).DefaultIfEmpty(0).Max() * 1.15)), _hzSpan.Minimum, _hzSpan.Maximum);
        var apply = new Button { Text = "Apply", AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var clear = new Button { Text = "Clear", AutoSize = true };
        clear.Click += (_, _) => _grid.Rows.Clear();
        apply.Click += (_, _) => Apply();
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        bar.Controls.AddRange([apply, cancel, clear]);
        Controls.Add(BuildGraph()); Controls.Add(bar); AcceptButton = apply; CancelButton = cancel;
    }

    private Control BuildGraph()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 65));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        toolbar.Controls.AddRange([new Label { Text = "Time span (s)", AutoSize = true }, _span,
            new Label { Text = "Frequency span ±Hz", AutoSize = true }, _hzSpan,
            new Label { Text = "Click to add; drag to move; right-click to remove", AutoSize = true }]);
        layout.Controls.Add(toolbar, 0, 0);
        layout.Controls.Add(_plot, 0, 1);
        layout.Controls.Add(_grid, 0, 2);
        _span.ValueChanged += (_, _) => _plot.Invalidate();
        _hzSpan.ValueChanged += (_, _) => _plot.Invalidate();
        _grid.CellValueChanged += (_, _) => _plot.Invalidate();
        _grid.RowsAdded += (_, _) => _plot.Invalidate();
        _grid.RowsRemoved += (_, _) => _plot.Invalidate();
        _plot.Paint += (_, args) => DrawGraph(args.Graphics);
        _plot.MouseDown += (_, args) => EditNode(args);
        _plot.MouseMove += (_, args) => { if (_dragged is not null && args.Button == MouseButtons.Left) MoveNode(_dragged, args.Location); };
        _plot.MouseUp += (_, _) => { _dragged = null; _plot.Capture = false; };
        return layout;
    }

    private IEnumerable<(DataGridViewRow Row, double Time, double Hz)> ReadNodes()
    {
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (!row.IsNewRow && double.TryParse(Convert.ToString(row.Cells[0].Value, CultureInfo.CurrentCulture), out double time) &&
                double.TryParse(Convert.ToString(row.Cells[1].Value, CultureInfo.CurrentCulture), out double hz) &&
                double.IsFinite(time) && double.IsFinite(hz)) yield return (row, time, hz);
        }
    }

    private Rectangle PlotBounds => new(72, 12, Math.Max(1, _plot.Width - 88), Math.Max(1, _plot.Height - 42));

    private PointF GraphPoint(double time, double hz)
    {
        var box = PlotBounds;
        return new(box.Left + (float)(time / (double)_span.Value * box.Width),
            box.Top + (float)((1 - hz / (double)_hzSpan.Value) * box.Height / 2));
    }

    private void DrawGraph(Graphics graphics)
    {
        var box = PlotBounds;
        using var grid = new Pen(Color.FromArgb(53, 67, 83));
        using var line = new Pen(Color.FromArgb(121, 190, 255), 2);
        using var label = new SolidBrush(Color.FromArgb(170, 189, 210));
        using var point = new SolidBrush(Color.FromArgb(85, 197, 150));
        for (int i = 0; i <= 4; i++)
        {
            float x = box.Left + box.Width * i / 4f, y = box.Top + box.Height * i / 4f;
            graphics.DrawLine(grid, x, box.Top, x, box.Bottom);
            graphics.DrawLine(grid, box.Left, y, box.Right, y);
            graphics.DrawString($"{(double)_span.Value * i / 4:F1}", Font, label, x - 8, box.Bottom + 4);
            graphics.DrawString($"{(double)_hzSpan.Value * (1 - i / 2.0):F0}", Font, label, 3, y - 7);
        }
        var nodes = ReadNodes().OrderBy(n => n.Time).Select(n => GraphPoint(n.Time, n.Hz)).ToArray();
        var state = graphics.Save();
        graphics.SetClip(box);
        if (nodes.Length > 1) graphics.DrawLines(line, nodes);
        foreach (var n in nodes) graphics.FillEllipse(point, n.X - 4, n.Y - 4, 8, 8);
        graphics.Restore(state);
    }

    private void EditNode(MouseEventArgs args)
    {
        if (!PlotBounds.Contains(args.Location)) return;
        var nearest = ReadNodes().Select(n => (n.Row, Point: GraphPoint(n.Time, n.Hz)))
            .Where(n => Math.Abs(n.Point.X - args.X) <= 9 && Math.Abs(n.Point.Y - args.Y) <= 9)
            .OrderBy(n => Math.Abs(n.Point.X - args.X) + Math.Abs(n.Point.Y - args.Y)).FirstOrDefault();
        if (args.Button == MouseButtons.Right)
        {
            if (nearest.Row is not null) _grid.Rows.Remove(nearest.Row);
            return;
        }
        if (args.Button != MouseButtons.Left) return;
        _dragged = nearest.Row ?? _grid.Rows[_grid.Rows.Add()];
        _plot.Capture = true;
        MoveNode(_dragged, args.Location);
    }

    private void MoveNode(DataGridViewRow row, Point location)
    {
        var box = PlotBounds;
        double time = Math.Clamp((location.X - box.Left) / (double)box.Width, 0, 1) * (double)_span.Value;
        double hz = (1 - 2 * Math.Clamp((location.Y - box.Top) / (double)box.Height, 0, 1)) * (double)_hzSpan.Value;
        row.Cells[0].Value = Math.Round(time, 3);
        row.Cells[1].Value = Math.Round(hz, 1);
        _plot.Invalidate();
    }

    private void Apply()
    {
        _grid.EndEdit();
        var points = new List<ReplayFrequencyKnot>();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.IsNewRow) continue;
            if (!double.TryParse(Convert.ToString(row.Cells[0].Value, CultureInfo.CurrentCulture), out double seconds) ||
                !double.TryParse(Convert.ToString(row.Cells[1].Value, CultureInfo.CurrentCulture), out double hz) ||
                !double.IsFinite(seconds) || !double.IsFinite(hz) || seconds < 0 || seconds > long.MaxValue / (double)_rate)
            { MessageBox.Show(this, RemoteUi.Text("Enter valid time and frequency values")); return; }
            points.Add(new ReplayFrequencyKnot { SampleIndex = (long)Math.Round(seconds * _rate), OffsetHz = hz });
        }
        if (points.Select(p => p.SampleIndex).Distinct().Count() != points.Count)
        { MessageBox.Show(this, RemoteUi.Text("Trajectory times must be unique")); return; }
        Points.AddRange(points.OrderBy(p => p.SampleIndex));
        DialogResult = DialogResult.OK;
    }
}
