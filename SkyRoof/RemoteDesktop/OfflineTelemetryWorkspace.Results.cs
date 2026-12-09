using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private long _validFrames, _invalidFrames, _unverifiedFrames;
    private readonly ListView _fieldGrid = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
    private readonly PictureBox _qualityPlot = new() { Dock = DockStyle.Top, Height = 112, BackColor = Color.FromArgb(12, 20, 34) };
    private readonly Label _resultSummary = new() { AutoSize = true };
    private readonly ListView _overviewFields = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
    private readonly TextBox _frameSignalDetails = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };

    private void PaintQuality(Graphics g)
    {
        g.Clear(_qualityPlot.BackColor);
        var rows = new List<(double Time, double? Snr, double? Cfo)>();
        foreach (ListViewItem item in _frames.Items)
        {
            if (item.Tag is not string raw) continue;
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            double? Read(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double n) && double.IsFinite(n) ? n : null;
            if (Read("recordingSeconds") is double t) rows.Add((t, Read("snrDb"), Read("cfoHz")));
        }
        int width = _qualityPlot.Width / 2;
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
        var item = new ListViewItem([FormatNumber(root, "recordingSeconds", "F2"), ReadText(root, "framing") ?? "",
            status, FormatNumber(root, "snrDb", "F1"), FormatNumber(root, "cfoHz", "F1"),
            ((ReadText(root, "hex")?.Length ?? 0) / 2).ToString(CultureInfo.InvariantCulture)]) { Tag = line };
        _frames.Items.Add(item);
        if (crc == JsonValueKind.True && root.TryGetProperty("fields", out var verifiedFields) && verifiedFields.ValueKind == JsonValueKind.Array && verifiedFields.GetArrayLength() > 0)
        {
            _overviewFields.BeginUpdate();
            try
            {
                _overviewFields.Items.Clear();
                foreach (var field in verifiedFields.EnumerateArray())
                    _overviewFields.Items.Add(new ListViewItem([ReadText(field, "name") ?? "",
                        ReadText(field, "value") ?? (field.TryGetProperty("value", out var v) ? v.ToString() : "")]));
            }
            finally { _overviewFields.EndUpdate(); }
        }
        if (_frames.Items.Count > 500) _frames.Items.RemoveAt(0);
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
        _fieldGrid.Items.Clear();
        if (_frames.SelectedItems.Count == 0 || _frames.SelectedItems[0].Tag is not string raw)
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
                _fieldGrid.Items.Add(new ListViewItem([name, value]));
            }
        if (root.TryGetProperty("aricaMessage", out var message) && message.ValueKind == JsonValueKind.Object)
            text.AppendLine(message.ToString());
        var note = ReadText(root, "note");
        if (!string.IsNullOrWhiteSpace(note)) text.AppendLine(note);
        text.AppendLine().AppendLine("HEX").AppendLine(ReadText(root, "hex"));
        _frameDetails.Text = text.ToString();
    }
}
