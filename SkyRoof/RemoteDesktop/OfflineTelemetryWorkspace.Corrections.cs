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
            _historicalConfig = editor.Result;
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
        using var editor = new ReplayTrajectoryEditor(_frequencyKnots, _info?.SampleRate ?? (int)_rate.Value);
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
    internal List<ReplayFrequencyKnot> Points { get; } = [];

    internal ReplayTrajectoryEditor(IEnumerable<ReplayFrequencyKnot> points, int rate)
    {
        _rate = rate;
        Text = "Frequency trajectory"; Width = 580; Height = 420; StartPosition = FormStartPosition.CenterParent;
        _grid.Columns.Add("time", "Time (s)"); _grid.Columns.Add("offset", "Offset Hz");
        foreach (var p in points) _grid.Rows.Add(p.SampleIndex / (double)rate, p.OffsetHz);
        var apply = new Button { Text = "Apply", AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var clear = new Button { Text = "Clear", AutoSize = true };
        clear.Click += (_, _) => _grid.Rows.Clear();
        apply.Click += (_, _) => Apply();
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        bar.Controls.AddRange([apply, cancel, clear]);
        Controls.Add(_grid); Controls.Add(bar); AcceptButton = apply; CancelButton = cancel;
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
