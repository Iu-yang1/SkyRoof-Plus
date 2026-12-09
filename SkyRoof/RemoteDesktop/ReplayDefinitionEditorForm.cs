using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SkyRoof.Remote.Dsp;

namespace SkyRoof.RemoteDesktop;

internal sealed class ReplayDefinitionEditorForm : RemoteLocalizedForm
{
    private readonly JsonObject _document;
    private readonly TextBox _id = new() { Width = 180 };
    private readonly TextBox _norad = new() { Width = 160 };
    private readonly ComboBox _layout = new() { Width = 150, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _newLayout = new() { Width = 100 };
    private readonly DataGridView _fields = new() { Dock = DockStyle.Fill, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, AutoSize = true };
    private readonly string[] _keys = ["name", "type", "bits", "pos", "scale", "offset", "units", "endian"];
    private string? _activeLayout;
    internal string? DefinitionJson { get; private set; }

    internal ReplayDefinitionEditorForm(int? norad, string? source = null)
    {
        _document = source is null ? new JsonObject
        {
            ["id"] = "custom", ["norad"] = new JsonArray(JsonValue.Create(norad ?? 0)),
            ["endian"] = "be", ["bitOrder"] = "msb", ["default"] = "telemetry",
            ["layouts"] = new JsonObject { ["telemetry"] = new JsonObject { ["fields"] = new JsonArray() } }
        } : JsonNode.Parse(source, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?.AsObject()
            ?? throw new InvalidDataException("Invalid telemetry definition.");
        Text = "Telemetry definition editor";
        Size = new Size(1000, 580);
        MinimumSize = new Size(680, 380);
        StartPosition = FormStartPosition.CenterParent;
        _id.Text = _document["id"]?.ToString() ?? "";
        _norad.Text = string.Join(", ", _document["norad"]?.AsArray().Select(node => node?.ToString()) ?? []);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        var add = new Button { Text = "Add layout", AutoSize = true };
        var save = new Button { Text = "Save definition", AutoSize = true };
        var close = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        bar.Controls.AddRange([new Label { Text = "Parser", AutoSize = true }, _id,
            new Label { Text = "NORAD", AutoSize = true }, _norad, _layout, _newLayout, add, save, close]);
        foreach (string key in _keys) _fields.Columns.Add(key, key);
        _layout.Items.AddRange(Layouts.Select(pair => pair.Key).Cast<object>().ToArray());
        _layout.SelectedIndexChanged += (_, _) => Perform(() => LoadLayout(_layout.Text));
        add.Click += (_, _) => Perform(AddLayout);
        save.Click += (_, _) => Perform(Save);
        Controls.Add(_fields); Controls.Add(_status); Controls.Add(bar);
        CancelButton = close;
        if (_layout.Items.Count > 0) _layout.SelectedIndex = 0;
    }

    private JsonObject Layouts => _document["layouts"]?.AsObject() ?? throw new InvalidDataException("Missing layouts.");

    private void Perform(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidDataException or InvalidOperationException or NotSupportedException or JsonException or OverflowException)
        { _status.Text = error.Message; }
    }

    private void LoadLayout(string name)
    {
        SaveRows();
        _activeLayout = name;
        _fields.Rows.Clear();
        foreach (var field in Layouts[name]?["fields"]?.AsArray() ?? new JsonArray())
        {
            var node = field?.AsObject() ?? throw new InvalidDataException("Invalid field.");
            int row = _fields.Rows.Add(_keys.Select(key => (object?)(node[key]?.ToString() ?? "")).ToArray());
            _fields.Rows[row].Tag = node.DeepClone();
        }
    }

    private void SaveRows()
    {
        if (_activeLayout is null) return;
        _fields.EndEdit();
        var fields = new JsonArray();
        foreach (DataGridViewRow row in _fields.Rows)
        {
            if (row.IsNewRow) continue;
            var node = row.Tag is JsonObject original ? (JsonObject)original.DeepClone() : new JsonObject();
            for (int i = 0; i < _keys.Length; i++)
                SetValue(node, _keys[i], Convert.ToString(row.Cells[i].Value, CultureInfo.InvariantCulture) ?? "");
            fields.Add(node);
        }
        (Layouts[_activeLayout]?.AsObject() ?? throw new InvalidDataException("Missing layout."))["fields"] = fields;
    }

    private static void SetValue(JsonObject node, string key, string value)
    {
        if (value == (node[key]?.ToString() ?? "")) return;
        if (value.Length == 0) { node.Remove(key); return; }
        node[key] = key switch
        {
            "bits" or "pos" => JsonValue.Create(int.Parse(value, CultureInfo.InvariantCulture)),
            "scale" or "offset" => JsonValue.Create(double.Parse(value, CultureInfo.InvariantCulture)),
            _ => JsonValue.Create(value)
        };
    }

    private void AddLayout()
    {
        string name = _newLayout.Text.Trim();
        if (name.Length == 0 || Layouts.ContainsKey(name)) return;
        Layouts[name] = new JsonObject { ["fields"] = new JsonArray() };
        _layout.Items.Add(name);
        _layout.SelectedItem = name;
    }

    private void Save()
    {
        SaveRows();
        _document["id"] = _id.Text.Trim();
        _document["norad"] = new JsonArray(_norad.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(value => (JsonNode?)JsonValue.Create(int.Parse(value, CultureInfo.InvariantCulture))).ToArray());
        string json = _document.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var definition = TelemetryPayloadRoute.Parse(json).Definition;
        if (string.IsNullOrWhiteSpace(definition.Id) || definition.Norad.Count == 0 || definition.Norad.Any(id => id <= 0))
            throw new InvalidDataException("Provide a parser ID and valid NORAD IDs.");
        DefinitionJson = json;
        DialogResult = DialogResult.OK;
    }
}
