using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private long _validFrames, _invalidFrames, _unverifiedFrames;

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
        if (_frames.Items.Count > 500) _frames.Items.RemoveAt(0);
    }

    private void UpdateFrameCount() =>
        _frameCount.Text = $"CRC OK {_validFrames:N0} · CRC FAIL {_invalidFrames:N0} · {RemoteUi.Text("Unverified")} {_unverifiedFrames:N0}";

    private static string FormatNumber(JsonElement root, string name, string format) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number)
            ? number.ToString(format, CultureInfo.InvariantCulture) : "—";

    private void ShowSelectedFrame()
    {
        if (_frames.SelectedItems.Count == 0 || _frames.SelectedItems[0].Tag is not string raw)
        { _frameDetails.Clear(); return; }
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        var text = new StringBuilder();
        text.AppendLine("UTC: " + (ReadText(root, "capturedUtc") ?? RemoteUi.Text("UTC unknown")));
        text.AppendLine("CFO: " + FormatNumber(root, "cfoHz", "F1") + " Hz  /  SNR: " + FormatNumber(root, "snrDb", "F1") + " dB");
        if (root.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
            foreach (var field in fields.EnumerateArray())
                text.AppendLine($"{ReadText(field, "name")}: {ReadText(field, "value") ?? field.GetProperty("value").ToString()}");
        if (root.TryGetProperty("aricaMessage", out var message) && message.ValueKind == JsonValueKind.Object)
            text.AppendLine(message.ToString());
        var note = ReadText(root, "note");
        if (!string.IsNullOrWhiteSpace(note)) text.AppendLine(note);
        text.AppendLine().AppendLine("HEX").AppendLine(ReadText(root, "hex"));
        _frameDetails.Text = text.ToString();
    }
}
