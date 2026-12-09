using System.Text.RegularExpressions;
using System.Text.Json;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class OfflineTelemetryWorkspace
{
    private int _spanIndex;
    private ListViewItem? _locatedField;

    private static (int Start, int Length)[] ReadBitSpans(JsonElement field)
    {
        if (field.TryGetProperty("bitSpans", out var ranges) && ranges.ValueKind == JsonValueKind.Array)
        {
            var spans = ranges.EnumerateArray().Select(span => (Start: span.GetProperty("bitOffset").GetInt32(), Length: span.GetProperty("bitLength").GetInt32())).ToArray();
            if (spans.Length > 0) return spans;
        }
        return FrameNumber(field, "bitOffset") is double start && FrameNumber(field, "bitLength") is double length && start >= 0 && length > 0
            ? [((int)start, (int)length)] : [];
    }

    private int[] HexPositions()
    {
        string text = _frameDetails.Text;
        int header = text.IndexOf("HEX / ASCII", StringComparison.Ordinal);
        if (header < 0) return [];
        return Regex.Matches(text[header..], @"(?m)^([0-9A-F]{4,8})  ((?:[0-9A-F]{2} ?)+)")
            .Cast<Match>().SelectMany(row => Regex.Matches(row.Groups[2].Value, "[0-9A-F]{2}").Cast<Match>()
                .Select(value => header + row.Groups[2].Index + value.Index)).ToArray();
    }

    private void LocateFieldBytes()
    {
        if (_fieldGrid.SelectedItems.Count == 0 || _fieldGrid.SelectedItems[0].Tag is not ValueTuple<int, int>[] spans || spans.Length == 0) return;
        var item = _fieldGrid.SelectedItems[0];
        _spanIndex = ReferenceEquals(_locatedField, item) ? (_spanIndex + 1) % spans.Length : 0;
        _locatedField = item;
        var span = spans[_spanIndex];
        _status.Text = $"{item.Text}: {_spanIndex + 1}/{spans.Length} · bit {span.Item1}, length {span.Item2}";
        int[] positions = HexPositions();
        int first = span.Item1 / 8, last = (span.Item1 + span.Item2 - 1) / 8;
        if (first < 0 || last >= positions.Length) return;
        _inspectorTabs.SelectedIndex = 1;
        _frameDetails.Focus();
        _frameDetails.Select(positions[first], positions[last] + 2 - positions[first]);
        _frameDetails.ScrollToCaret();
    }

    private void LocateByteField()
    {
        int pos = _frameDetails.SelectionStart;
        int index = Array.FindIndex(HexPositions(), start => pos >= start && pos < start + 2);
        if (index < 0) return;
        foreach (ListViewItem item in _fieldGrid.Items)
        {
            if (item.Tag is not ValueTuple<int, int>[] spans || !spans.Any(span => span.Item1 < (index + 1) * 8 && span.Item1 + span.Item2 > index * 8)) continue;
            _inspectorTabs.SelectedIndex = 0;
            _fieldGrid.SelectedItems.Clear();
            item.Selected = true;
            item.EnsureVisible();
            _fieldGrid.Focus();
            break;
        }
    }
}
