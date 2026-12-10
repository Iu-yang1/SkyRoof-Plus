using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private long _validFrames, _invalidFrames, _unverifiedFrames;
    private sealed record ReplayFrameRow((long Offset, int Length) Location, string[] Columns, double? Time, double? Snr, double? Cfo, bool? Verified);
    private readonly List<ReplayFrameRow> _frameRows = [];
    private readonly ReplayFrameSpool _frameSpool = new();
    private string? _inspectedFrame;
    private readonly ComboBox _trendField = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly Dictionary<string, List<(double Time, double Value)>> _fieldTrends = new(StringComparer.Ordinal);
    private void AddTrendPoint(JsonElement frame, JsonElement field, double time)
    {
        string name = ReadText(field, "name") ?? "";
        string id = ReadText(field, "fieldId") ?? name;
        string source = ReadText(field, "source") ?? ReadText(frame, "parserId") ?? "legacy";
        string packet = ReadText(frame, "packetLayout") ?? FormatNumber(frame, "packetType", "F0");
        string unit = ReadText(field, "unit") ?? "";
        double? numeric = FrameNumber(field, "numericValue");
        if (numeric is null && !field.TryGetProperty("numericValue", out _))
        {
            // Old archives contain display strings rather than typed values.
            string value = ReadText(field, "value") ?? "";
            int split = value.IndexOf(' ');
            string number = split < 0 ? value : value[..split];
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double legacy) || !double.IsFinite(legacy)) return;
            numeric = legacy;
            unit = split < 0 ? "" : value[(split + 1)..].Trim();
        }
        if (name.Length == 0 || numeric is not double point) return;
        string key = $"{source}/{packet}/{id}" + (unit.Length > 0 ? $" ({unit})" : "");
        if (!_fieldTrends.TryGetValue(key, out var points))
        {
            points = [];
            _fieldTrends.Add(key, points);
            _trendField.Items.Add(key);
        }
        points.Add((time, point));
    }
    private readonly CheckBox _pinFrame = new() { Text = "Pin frame", AutoSize = true };
    private readonly CheckBox _showFailedEvents = new() { Text = "Show failed frames", AutoSize = true };

    private static double? FrameNumber(JsonElement root, string key) =>
        root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number &&
        v.TryGetDouble(out double n) && double.IsFinite(n) ? n : null;

    private string? SelectedFrameRaw() => _frames.SelectedIndices.Count == 0 ? null :
        _frameSpool.Read(_frameRows[_frames.SelectedIndices[0]].Location);

    private void ClearFrameIndex()
    {
        _frames.SelectedIndices.Clear();
        _frames.VirtualListSize = 0;
        _frameRows.Clear();
        _frameSpool.Clear();
        _fieldTrends.Clear();
        while (_trendField.Items.Count > 1) _trendField.Items.RemoveAt(_trendField.Items.Count - 1);
        if (_trendField.Items.Count > 0) _trendField.SelectedIndex = 0;
        _pinFrame.Checked = false;
        _inspectedFrame = null;
        _frameDetails.Clear();
        _frameSignalDetails.Clear();
        _fieldGrid.Items.Clear();
    }

    private readonly ListView _fieldGrid = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
    private readonly PictureBox _qualityPlot = new() { Dock = DockStyle.Top, Height = 112, BackColor = Color.FromArgb(12, 20, 34) };
    private readonly Label _resultSummary = new() { AutoSize = true };
    private readonly ListView _overviewFields = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
    private readonly TextBox _frameSignalDetails = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };

    private void PaintQuality(Graphics g)
    {
        g.Clear(_qualityPlot.BackColor);
        var rows = _frameRows.Where(row => row.Time.HasValue).Select(row =>
            (Time: row.Time.GetValueOrDefault(), row.Snr, row.Cfo)).ToArray();
        int width = _qualityPlot.Width / 2;
        if (_trendField.SelectedIndex > 0 && _trendField.SelectedItem is string field && _fieldTrends.TryGetValue(field, out var points))
        {
            width = _qualityPlot.Width;
            Draw(field, points.ToArray(), 0, Color.Turquoise);
            return;
        }
        Draw("SNR (dB)", rows.Where(r => r.Snr.HasValue).Select(r => (r.Time, r.Snr.GetValueOrDefault())).ToArray(), 0, Color.Turquoise);
        Draw("CFO (Hz)", rows.Where(r => r.Cfo.HasValue).Select(r => (r.Time, r.Cfo.GetValueOrDefault())).ToArray(), width, Color.Gold);
        void Draw(string title, (double Time, double Value)[] points, int x, Color color)
        {
            int h = _qualityPlot.Height;
            if (width < 50 || h < 50) return;
            using var brush = new SolidBrush(color);
            if (points.Length == 0) { g.DrawString(title + " · —", Font, brush, x + 8, 5); return; }
            double t0 = points.Min(p => p.Time), t1 = points.Max(p => p.Time);
            double lo = points.Min(p => p.Value), hi = points.Max(p => p.Value);
            g.DrawString($"{title}  {lo:F1}…{hi:F1}", Font, brush, x + 8, 5);
            foreach (var p in points)
            {
                float px = x + 8 + (float)((p.Time - t0) / Math.Max(.001, t1 - t0)) * (width - 16);
                float py = 25 + (float)(1 - (p.Value - lo) / Math.Max(.001, hi - lo)) * (h - 45);
                g.FillEllipse(brush, px - 1.5f, py - 1.5f, 3, 3);
            }
            g.DrawString($"{t0:F1}–{t1:F1} s", Font, brush, x + 8, h - 19);
        }
    }

    private void AddFrame(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        var crc = root.TryGetProperty("crcValid", out var value) ? value.ValueKind : JsonValueKind.Null;
        string status;
        switch (crc)
        {
            case JsonValueKind.True: _validFrames++; status = "CRC OK"; break;
            case JsonValueKind.False: _invalidFrames++; status = "CRC FAIL"; break;
            default: _unverifiedFrames++; status = "UNVERIFIED"; break;
        }
        string[] columns = [FormatNumber(root, "recordingSeconds", "F2"), ReadText(root, "framing") ?? "",
            status, FormatNumber(root, "snrDb", "F1"), FormatNumber(root, "cfoHz", "F1"),
            ((ReadText(root, "hex")?.Length ?? 0) / 2).ToString(CultureInfo.InvariantCulture)];
        _frameRows.Add(new(_frameSpool.Append(line), columns, FrameNumber(root, "recordingSeconds"), FrameNumber(root, "snrDb"), FrameNumber(root, "cfoHz"),
            crc == JsonValueKind.True ? true : crc == JsonValueKind.False ? false : null));
        if (crc == JsonValueKind.True && root.TryGetProperty("fields", out var verifiedFields) && verifiedFields.ValueKind == JsonValueKind.Array && verifiedFields.GetArrayLength() > 0)
        {
            _overviewFields.BeginUpdate();
            try
            {
                _overviewFields.Items.Clear();
                foreach (var field in verifiedFields.EnumerateArray())
                {
                    _overviewFields.Items.Add(new ListViewItem([ReadText(field, "name") ?? "",
                        ReadText(field, "value") ?? (field.TryGetProperty("value", out var v) ? v.ToString() : "")]));
                    if (_frameRows[^1].Time is double at) AddTrendPoint(root, field, at);
                }
            }
            finally { _overviewFields.EndUpdate(); }
        }
    }

    private void UpdateFrameCount()
    {
        _frameCount.Text = $"CRC OK {_validFrames:N0} · CRC FAIL {_invalidFrames:N0} · {RemoteUi.Text("Unverified")} {_unverifiedFrames:N0}";
        _resultSummary.Text = _frameCount.Text;
        _qualityPlot.Invalidate();
        _eventTrack.Invalidate();
    }

    private static string FormatNumber(JsonElement root, string name, string format) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number)
            ? number.ToString(format, CultureInfo.InvariantCulture) : "—";

    private void ShowSelectedFrame()
    {
        if (_pinFrame.Checked && _inspectedFrame is not null) return;
        _fieldGrid.Items.Clear();
        _inspectedFrame = SelectedFrameRaw();
        if (_inspectedFrame is not string raw)
        { _frameDetails.Clear(); _frameSignalDetails.Clear(); return; }
        ShowInspector(true);
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        var text = new StringBuilder();
        text.AppendLine("UTC: " + (ReadText(root, "capturedUtc") ?? RemoteUi.Text("UTC unknown")));
        text.AppendLine("CFO: " + FormatNumber(root, "cfoHz", "F1") + " Hz  /  SNR: " + FormatNumber(root, "snrDb", "F1") + " dB");
        _frameSignalDetails.Text = "IQ: " + FormatNumber(root, "recordingSeconds", "F2") + " s" + Environment.NewLine + text + Environment.NewLine +
            "CRC: " + (root.TryGetProperty("crcValid", out var crc) ? crc.ToString() : "—");
        if (root.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
            foreach (var field in fields.EnumerateArray())
            {
                string name = ReadText(field, "name") ?? "";
                string value = ReadText(field, "value") ?? (field.TryGetProperty("value", out var v) ? v.ToString() : "");
                var item = new ListViewItem([name, value, ReadText(field, "rawValue") ?? "", FormatNumber(field, "bitOffset", "F0"), FormatNumber(field, "bitLength", "F0")]);
                var spans = ReadBitSpans(field);
                item.Tag = spans;
                if (spans.Length > 1)
                {
                    item.SubItems[3].Text = string.Join(", ", spans.Select(span => span.Start));
                    item.SubItems[4].Text = string.Join(", ", spans.Select(span => span.Length));
                }
                _fieldGrid.Items.Add(item);
            }
        if (root.TryGetProperty("aricaMessage", out var message) && message.ValueKind == JsonValueKind.Object)
            text.AppendLine(message.ToString());
        var note = ReadText(root, "note");
        if (!string.IsNullOrWhiteSpace(note)) text.AppendLine(note);
        string payloadStatus = ReadText(root, "payloadStatus") ?? (_fieldGrid.Items.Count > 0 ? "fields-available" : "unparsed");
        text.AppendLine(RemoteUi.Text("Payload status") + ": " + RemoteUi.Text(payloadStatus));
        if (ReadText(root, "parserId") is { } parser) text.AppendLine("Parser: " + parser);
        if (ReadText(root, "packetLayout") is { } layout) text.AppendLine("Layout: " + layout);
        text.AppendLine().AppendLine("HEX / ASCII").AppendLine(FormatHexDump(ReadText(root, "hex")));
        _frameDetails.Text = text.ToString();
        if (_fieldGrid.Items.Count == 0 || payloadStatus is "crc-failed" or "parser-error" or "unparsed" or "unknown-packet" or "header-only") _inspectorTabs.SelectedIndex = 1;
        else _inspectorTabs.SelectedIndex = 0;
    }
    private static string FormatHexDump(string? hex)
    {
        if (string.IsNullOrEmpty(hex)) return "";
        byte[] bytes = Convert.FromHexString(hex);
        var text = new StringBuilder();
        for (int offset = 0; offset < bytes.Length; offset += 8)
        {
            var row = bytes.AsSpan(offset, Math.Min(8, bytes.Length - offset)).ToArray();
            string digits = string.Join(" ", row.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
            string ascii = new(row.Select(b => b >= 32 && b < 127 ? (char)b : '.').ToArray());
            text.AppendLine($"{offset:X4}  {digits,-23}  {ascii}");
        }
        return text.ToString();
    }

    private string? InspectedHex()
    {
        if (_inspectedFrame is not string raw) return null;
        using var doc = JsonDocument.Parse(raw);
        return ReadText(doc.RootElement, "hex");
    }

    private Task CopyInspectedHexAsync()
    {
        if (InspectedHex() is { Length: > 0 } hex) Clipboard.SetText(hex);
        return Task.CompletedTask;
    }

    private async Task SaveInspectedBinAsync()
    {
        if (InspectedHex() is not { Length: > 0 } hex) return;
        using var dialog = new SaveFileDialog { FileName = "frame.bin", Filter = "Binary frame|*.bin|All files|*.*" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await File.WriteAllBytesAsync(dialog.FileName, Convert.FromHexString(hex), _lifetime.Token);
    }

}
