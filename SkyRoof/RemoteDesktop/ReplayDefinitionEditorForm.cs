using System.Text.Json;
using System.Text.Json.Nodes;
using SkyRoof.Remote.Dsp;

namespace SkyRoof.RemoteDesktop;

/// <summary>Lossless structured editor for the entire SkyTlm definition, including
/// nested groups, dispatch dictionaries, enums, expressions and route extensions.</summary>
internal sealed class ReplayDefinitionEditorForm : RemoteLocalizedForm
{
    private readonly TreeView _tree = new() { Dock = DockStyle.Fill, HideSelection = false };
    private readonly TextBox _key = new() { Dock = DockStyle.Top };
    private readonly ComboBox _kind = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _value = new() { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, AutoSize = true };
    private bool _loading;
    private sealed record Entry(string Key, string Kind, string Value);
    internal string? DefinitionJson { get; private set; }
    private static readonly string[] Kinds = ["object", "array", "string", "number", "boolean", "null"];

    internal ReplayDefinitionEditorForm(int? norad, string? source = null)
    {
        var document = source is null ? new JsonObject
        {
            ["id"] = "custom", ["norad"] = new JsonArray(JsonValue.Create(norad ?? 0)),
            ["endian"] = "be", ["bitOrder"] = "msb", ["default"] = "telemetry",
            ["layouts"] = new JsonObject { ["telemetry"] = new JsonObject { ["fields"] = new JsonArray() } }
        } : JsonNode.Parse(source, documentOptions: new JsonDocumentOptions
        { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?.AsObject()
            ?? throw new InvalidDataException("Invalid telemetry definition.");
        Text = "Telemetry definition editor";
        Size = new Size(1080, 700);
        MinimumSize = new Size(680, 400);
        StartPosition = FormStartPosition.CenterParent;
        _kind.Items.AddRange(Kinds);
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        split.Panel1.Controls.Add(_tree);
        split.Panel2.Controls.Add(BuildProperties());
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        bar.Controls.AddRange([Button("Add child", AddChild), Button("Delete node", DeleteNode),
            Button("Move up", () => Move(-1)), Button("Move down", () => Move(1)),
            Button("Duplicate node", Duplicate), Button("Save definition", Save),
            new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true }]);
        Controls.Add(split); Controls.Add(_status); Controls.Add(bar);
        _tree.Nodes.Add(BuildNode("Definition", document));
        _tree.Nodes[0].Expand();
        _tree.AfterSelect += (_, _) => LoadSelection();
        _kind.SelectedIndexChanged += (_, _) => { if (!_loading) RefreshValue(); };
        _tree.SelectedNode = _tree.Nodes[0];
        Shown += (_, _) => split.SplitterDistance = Math.Clamp(split.Width / 2, 100, split.Width - 100);
    }

    private Control BuildProperties()
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(12) };
        foreach (int row in Enumerable.Range(0, 7))
            panel.RowStyles.Add(new RowStyle(row == 5 ? SizeType.Percent : SizeType.AutoSize, row == 5 ? 100 : 0));
        panel.Controls.Add(new Label { Text = "Property name", AutoSize = true }, 0, 0);
        panel.Controls.Add(_key, 0, 1);
        panel.Controls.Add(new Label { Text = "Value type", AutoSize = true }, 0, 2);
        panel.Controls.Add(_kind, 0, 3);
        panel.Controls.Add(new Label { Text = "Property value / expression", AutoSize = true }, 0, 4);
        panel.Controls.Add(_value, 0, 5);
        panel.Controls.Add(Button("Apply property", Apply), 0, 6);
        return panel;
    }

    private Button Button(string label, Action action)
    {
        var button = new Button { Text = label, AutoSize = true };
        button.Click += (_, _) => Perform(action);
        return button;
    }

    private void Perform(Action action)
    {
        try { action(); _status.Text = ""; }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidDataException or InvalidOperationException or NotSupportedException or JsonException or OverflowException)
        { _status.Text = error.Message; }
    }

    private static TreeNode BuildNode(string key, JsonNode? node)
    {
        var kind = node?.GetValueKind() switch
        {
            JsonValueKind.Object => "object", JsonValueKind.Array => "array",
            JsonValueKind.String => "string", JsonValueKind.Number => "number",
            JsonValueKind.True or JsonValueKind.False => "boolean", _ => "null"
        };
        string value = kind == "string" ? node?.GetValue<string>() ?? "" : kind is "object" or "array" or "null" ? "" : node?.ToJsonString() ?? "";
        var entry = new Entry(key, kind, value);
        var tree = new TreeNode(Caption(entry)) { Tag = entry };
        if (node is JsonObject obj)
            foreach (var pair in obj) tree.Nodes.Add(BuildNode(pair.Key, pair.Value));
        if (node is JsonArray array)
            foreach (var item in array) tree.Nodes.Add(BuildNode("item", item));
        return tree;
    }

    private static string Caption(Entry entry) => entry.Key + " : " + entry.Kind +
        (entry.Kind is "object" or "array" or "null" ? "" : " = " + entry.Value);

    private static Entry Data(TreeNode node) => node.Tag as Entry ?? throw new InvalidDataException("Missing tree node metadata.");

    private void LoadSelection()
    {
        if (_tree.SelectedNode is not { } node) return;
        var entry = Data(node);
        _loading = true;
        _key.Text = entry.Key;
        _key.Enabled = node.Parent is { } parent && Data(parent).Kind == "object";
        _kind.SelectedItem = entry.Kind;
        _kind.Enabled = node.Parent is not null;
        _value.Text = entry.Value;
        _loading = false;
        RefreshValue();
    }

    private void RefreshValue() => _value.Enabled = _kind.Text is "string" or "number" or "boolean";

    private void Apply()
    {
        if (_tree.SelectedNode is not { } node || node.Parent is null) return;
        string key = _key.Enabled ? _key.Text.Trim() : "item";
        string kind = _kind.Text;
        if (key.Length == 0) throw new InvalidDataException("Property name is required.");
        if (node.Nodes.Count > 0 && kind is not ("object" or "array"))
            throw new InvalidDataException("Remove child nodes before converting a container to a scalar.");
        if (Data(node.Parent).Kind == "object" && node.Parent.Nodes.Cast<TreeNode>().Any(other => other != node && Data(other).Key == key))
            throw new InvalidDataException("Duplicate property name.");
        var entry = new Entry(key, kind, _value.Enabled ? _value.Text : "");
        if (kind is not ("object" or "array")) _ = Scalar(entry);
        node.Tag = entry; node.Text = Caption(entry);
    }

    private void AddChild()
    {
        if (_tree.SelectedNode is not { } parent || Data(parent).Kind is not ("object" or "array")) return;
        string key = "item";
        if (Data(parent).Kind == "object")
        {
            int index = 1;
            while (parent.Nodes.Cast<TreeNode>().Any(node => Data(node).Key == key)) key = "property" + index++;
        }
        var child = BuildNode(key, JsonValue.Create(""));
        parent.Nodes.Add(child); parent.Expand(); _tree.SelectedNode = child;
        _key.Focus();
    }

    private void DeleteNode()
    {
        if (_tree.SelectedNode is not { Parent: { } parent } node) return;
        node.Remove(); _tree.SelectedNode = parent;
    }

    private void Move(int delta)
    {
        if (_tree.SelectedNode is not { Parent: { } parent } node) return;
        int target = node.Index + delta;
        if (target < 0 || target >= parent.Nodes.Count) return;
        node.Remove(); parent.Nodes.Insert(target, node); _tree.SelectedNode = node;
    }

    private void Duplicate()
    {
        if (_tree.SelectedNode is not { Parent: { } parent } node) return;
        string key = Data(node).Key;
        if (Data(parent).Kind == "object")
        {
            string prefix = key + "_copy"; key = prefix; int suffix = 1;
            while (parent.Nodes.Cast<TreeNode>().Any(other => Data(other).Key == key)) key = prefix + suffix++;
        }
        var duplicate = BuildNode(key, Materialize(node));
        parent.Nodes.Insert(node.Index + 1, duplicate); _tree.SelectedNode = duplicate;
    }

    private static JsonNode? Scalar(Entry entry) => entry.Kind switch
    {
        "string" => JsonValue.Create(entry.Value),
        "number" => JsonNode.Parse(entry.Value) is JsonValue number && number.GetValueKind() == JsonValueKind.Number
            ? number : throw new FormatException("Enter a JSON number."),
        "boolean" => JsonValue.Create(bool.Parse(entry.Value)),
        "null" => null,
        _ => throw new InvalidDataException("Unknown property type.")
    };

    private static JsonNode? Materialize(TreeNode node)
    {
        var entry = Data(node);
        if (entry.Kind == "array") return new JsonArray(node.Nodes.Cast<TreeNode>().Select(Materialize).ToArray());
        if (entry.Kind != "object") return Scalar(entry);
        var result = new JsonObject();
        foreach (TreeNode child in node.Nodes) result.Add(Data(child).Key, Materialize(child));
        return result;
    }

    internal string SnapshotDefinition() => Materialize(_tree.Nodes[0])?.ToJsonString(new JsonSerializerOptions { WriteIndented = true })
        ?? throw new InvalidDataException("Missing definition.");

    private void Save()
    {
        Apply();
        string json = SnapshotDefinition();
        var definition = TelemetryPayloadRoute.Parse(json).Definition;
        if (string.IsNullOrWhiteSpace(definition.Id) || definition.Norad.Count == 0 || definition.Norad.Any(id => id <= 0))
            throw new InvalidDataException("Provide a parser ID and valid NORAD IDs.");
        DefinitionJson = json;
        DialogResult = DialogResult.OK;
    }
}
