using System.Text.Json;
using System.Text;

namespace SkyRoof.RemoteDesktop;

internal sealed class ReplayDerivedResultsForm : RemoteLocalizedForm
{
    private readonly string[] _lines;
    private readonly ListView _frames = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, VirtualMode = true, MultiSelect = false };
    private readonly ListView _fields = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
    private readonly TextBox _raw = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 10) };
    private readonly Label _summary = new() { Dock = DockStyle.Top, AutoSize = true };
    private readonly TabControl _details = new() { Dock = DockStyle.Fill };
    private string? _hex;

    internal ReplayDerivedResultsForm(string file, string[] lines)
    {
        _lines = lines;
        Text = RemoteUi.Text("Derived telemetry results");
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1000, 680);
        MinimumSize = new Size(650, 400);
        foreach (var (title, width) in new[] { ("Time (s)", 90), ("Framing", 95), ("CRC", 70), ("Payload status", 140), ("Parser", 130) })
            _frames.Columns.Add(RemoteUi.Text(title), width);
        _frames.RetrieveVirtualItem += (_, e) => e.Item = FrameRow(e.ItemIndex);
        _frames.VirtualListSize = lines.Length;
        _frames.SelectedIndexChanged += (_, _) => InspectFrame();
        _fields.Columns.Add(RemoteUi.Text("Field"), 175);
        _fields.Columns.Add(RemoteUi.Text("Value"), 175);
        var parsed = new TabPage("Parsed fields"); parsed.Controls.Add(_fields);
        var raw = new TabPage("Raw frame"); raw.Controls.Add(_raw);
        _details.TabPages.AddRange([parsed, raw]);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        var copy = new Button { Text = "Copy HEX", AutoSize = true };
        copy.Click += (_, _) => { if (_hex is { Length: > 0 } value) Clipboard.SetText(value); };
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.OK };
        bar.Controls.AddRange([copy, close]);
        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(_details);
        right.Controls.Add(_summary);
        var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(960, 560), SplitterDistance = 540 };
        split.Panel1.Controls.Add(_frames); split.Panel2.Controls.Add(right);
        Controls.Add(split); Controls.Add(bar);
        Controls.Add(new Label { Dock = DockStyle.Top, AutoSize = true, Text = $"{Path.GetFileName(file)} · {lines.Length:N0}" });
        CancelButton = close;
    }

    private static string Value(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "—";

    private ListViewItem FrameRow(int index)
    {
        using var doc = JsonDocument.Parse(_lines[index]);
        var row = doc.RootElement;
        return new ListViewItem([Value(row, "recordingSeconds"), Value(row, "framing"), Value(row, "crcValid"),
            RemoteUi.Text(Value(row, "payloadStatus")), Value(row, "parserId")]);
    }

    private void InspectFrame()
    {
        _fields.Items.Clear(); _raw.Clear(); _hex = null; _summary.Text = "";
        if (_frames.SelectedIndices.Count == 0) return;
        using var doc = JsonDocument.Parse(_lines[_frames.SelectedIndices[0]]);
        var row = doc.RootElement;
        _summary.Text = $"{Value(row, "parserId")} · {Value(row, "packetLayout")} · {RemoteUi.Text(Value(row, "payloadStatus"))}";
        if (row.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
            foreach (var field in fields.EnumerateArray())
                _fields.Items.Add(new ListViewItem([Value(field, "name"), Value(field, "value")]));
        _hex = row.TryGetProperty("hex", out var hex) && hex.ValueKind == JsonValueKind.String ? hex.GetString() : null;
        if (_hex is { Length: > 0 } bytes)
        {
            var text = new StringBuilder();
            byte[] data = Convert.FromHexString(bytes);
            for (int offset = 0; offset < data.Length; offset += 16)
            {
                var chunk = data.AsSpan(offset, Math.Min(16, data.Length - offset)).ToArray();
                text.AppendLine($"{offset:X4}  {string.Join(" ", chunk.Select(b => b.ToString("X2"))),-47}  {new string(chunk.Select(b => b is >= 32 and < 127 ? (char)b : '.').ToArray())}");
            }
            _raw.Text = text.ToString();
        }
        _details.SelectedIndex = _fields.Items.Count == 0 || Value(row, "payloadStatus") is "header-only" or "unknown-packet" ? 1 : 0;
    }
}
