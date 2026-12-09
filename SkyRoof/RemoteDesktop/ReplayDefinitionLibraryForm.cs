using System.Security.Cryptography;
using VE3NEA.SkyTlm.Telemetry;

namespace SkyRoof.RemoteDesktop;

internal sealed class ReplayDefinitionLibraryForm : RemoteLocalizedForm
{
    private sealed record Entry(string Path, string Id, string Norad, string Layouts);
    private readonly string _folder = Path.Combine(VE3NEA.Utils.GetUserDataFolder(), "ReplayDefinitions");
    private readonly int? _norad;
    private readonly ListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, AutoSize = true };
    internal string? SelectedDefinition { get; private set; }

    internal ReplayDefinitionLibraryForm(int? norad = null)
    {
        _norad = norad;
        Text = "Telemetry definition library";
        Size = new Size(820, 460);
        MinimumSize = new Size(540, 300);
        StartPosition = FormStartPosition.CenterParent;
        Directory.CreateDirectory(_folder);
        foreach (var (title, width) in new[] { ("Parser", 190), ("NORAD", 180), ("Packet layouts", 360) })
            _list.Columns.Add(RemoteUi.Text(title), width);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        var import = new Button { Text = "Import telemetry definition", AutoSize = true };
        import.Click += (_, _) => Perform(Import);
        var use = new Button { Text = "Use selected definition", AutoSize = true, Enabled = false };
        use.Click += (_, _) =>
        {
            if (Selected() is not { } item) return;
            SelectedDefinition = item.Path; DialogResult = DialogResult.OK;
        };
        var current = new Button { Text = "Use current parser", AutoSize = true, Enabled = norad.HasValue };
        current.Click += (_, _) => { SelectedDefinition = null; DialogResult = DialogResult.OK; };
        var export = new Button { Text = "Export definition", AutoSize = true, Enabled = false };
        export.Click += (_, _) => Perform(Export);
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        _list.SelectedIndexChanged += (_, _) => { use.Enabled = norad.HasValue && Selected() is not null; export.Enabled = Selected() is not null; };
        bar.Controls.AddRange([import, use, current, export, close]);
        Controls.Add(_list); Controls.Add(_status); Controls.Add(bar);
        CancelButton = close;
        Reload();
    }

    private Entry? Selected() => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as Entry : null;

    private void Perform(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or ArgumentException)
        { _status.Text = error.Message; }
    }

    private static TelemetryDefinition ReadDefinition(string path)
    {
        var definition = TelemetryDefinition.Parse(File.ReadAllText(path));
        if (string.IsNullOrWhiteSpace(definition.Id) || definition.Norad is not { Count: > 0 } ||
            definition.Norad.Any(n => n <= 0) || definition.Layouts is not { Count: > 0 })
            throw new InvalidDataException("A definition requires an ID, valid NORAD IDs and packet layouts.");
        if (definition.Default is { } defaultLayout && !definition.Layouts.ContainsKey(defaultLayout))
            throw new InvalidDataException("Default packet layout is missing.");
        if (definition.Dispatch is { } dispatch && dispatch.Cases.Values.Any(layout => !definition.Layouts.ContainsKey(layout)))
            throw new InvalidDataException("Dispatch references a missing layout.");
        foreach (var layout in definition.Layouts)
        {
            if (layout.Value is null) throw new InvalidDataException("Invalid layout inheritance.");
            var chain = new HashSet<string>(StringComparer.Ordinal) { layout.Key };
            string? parent = layout.Value.Extends;
            while (parent is not null)
            {
                if (!chain.Add(parent) || !definition.Layouts.TryGetValue(parent, out var inherited) || inherited is null)
                    throw new InvalidDataException("Invalid layout inheritance.");
                parent = inherited.Extends;
            }
        }
        return definition;
    }

    private void Reload()
    {
        _list.Items.Clear();
        int invalid = 0;
        foreach (string path in Directory.EnumerateFiles(_folder, "*.json").OrderBy(path => path, StringComparer.Ordinal))
        {
            try
            {
                var definition = ReadDefinition(path);
                if (_norad is int norad && !definition.Norad.Contains(norad)) continue;
                var entry = new Entry(path, definition.Id ?? "", string.Join(", ", definition.Norad), string.Join(", ", definition.Layouts.Keys));
                _list.Items.Add(new ListViewItem([entry.Id, entry.Norad, entry.Layouts]) { Tag = entry });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
            { invalid++; Serilog.Log.Warning(error, "Invalid replay telemetry definition {File}", path); }
        }
        _status.Text = $"{_list.Items.Count} {RemoteUi.Text("Definitions")} · {invalid} {RemoteUi.Text("Invalid definitions")}";
    }

    private void Import()
    {
        using var dialog = new OpenFileDialog { Filter = "Telemetry definition|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var definition = ReadDefinition(dialog.FileName);
        if (_norad is int norad && !definition.Norad.Contains(norad))
            throw new InvalidDataException("Definition does not include the selected satellite.");
        byte[] bytes = File.ReadAllBytes(dialog.FileName);
        string target = Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(bytes)) + ".json");
        if (!File.Exists(target)) File.WriteAllBytes(target, bytes);
        Reload();
        foreach (ListViewItem item in _list.Items)
            if (item.Tag is Entry entry && entry.Path == target) { item.Selected = true; item.EnsureVisible(); break; }
    }

    private void Export()
    {
        if (Selected() is not { } entry) return;
        using var dialog = new SaveFileDialog { FileName = Path.GetFileName(entry.Path), Filter = "Telemetry definition|*.json" };
        if (dialog.ShowDialog(this) == DialogResult.OK) File.Copy(entry.Path, dialog.FileName, overwrite: true);
    }
}
