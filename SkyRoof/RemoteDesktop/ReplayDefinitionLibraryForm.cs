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
        var create = new Button { Text = "New definition", AutoSize = true };
        create.Click += (_, _) => Perform(() => EditDefinition(null));
        var edit = new Button { Text = "Edit definition", AutoSize = true };
        edit.Click += (_, _) => Perform(() => { if (Selected() is { } entry) EditDefinition(entry.Path); });
        var coverage = new Button { Text = "Protocol coverage", AutoSize = true };
        coverage.Click += (_, _) => Perform(ShowCoverage);
        bar.Controls.AddRange([import, create, edit, use, current, export, coverage, close]);
        Controls.Add(_list); Controls.Add(_status); Controls.Add(bar);
        CancelButton = close;
        Reload();
    }

    private Entry? Selected() => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as Entry : null;

    private void Perform(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or ArgumentException or NotSupportedException or InvalidOperationException)
        { _status.Text = error.Message; }
    }

    private static TelemetryDefinition ReadDefinition(string path)
    {
        var definition = SkyRoof.Remote.Dsp.TelemetryPayloadRoute.Parse(File.ReadAllText(path)).Definition;
        if (string.IsNullOrWhiteSpace(definition.Id) || definition.Norad is not { Count: > 0 } || definition.Norad.Any(n => n <= 0))
            throw new InvalidDataException("A definition requires an ID, valid NORAD IDs and packet layouts.");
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
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or NotSupportedException or InvalidOperationException or ArgumentException)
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
        Store(File.ReadAllBytes(dialog.FileName));
    }

    private void EditDefinition(string? path)
    {
        using var editor = new ReplayDefinitionEditorForm(_norad, path is null ? null : File.ReadAllText(path));
        if (editor.ShowDialog(this) == DialogResult.OK && editor.DefinitionJson is { } json) Store(System.Text.Encoding.UTF8.GetBytes(json));
    }

    private void Store(byte[] bytes)
    {
        var definition = SkyRoof.Remote.Dsp.TelemetryPayloadRoute.Parse(System.Text.Encoding.UTF8.GetString(bytes)).Definition;
        if (_norad is int norad && !definition.Norad.Contains(norad)) throw new InvalidDataException("Definition does not include the selected satellite.");
        string target = Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(bytes)) + ".json");
        if (!File.Exists(target)) File.WriteAllBytes(target, bytes);
        Reload();
        foreach (ListViewItem item in _list.Items)
            if (item.Tag is Entry entry && entry.Path == target) { item.Selected = true; item.EnsureVisible(); break; }
    }

    private void ShowCoverage()
    {
        using var window = new RemoteLocalizedForm { Text = "Protocol coverage", Size = new Size(960, 580), StartPosition = FormStartPosition.CenterParent };
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true };
        foreach (var (title, width) in new[] { ("Parser", 180), ("NORAD", 180), ("Packet layouts", 240), ("Evidence", 300) })
            list.Columns.Add(RemoteUi.Text(title), width);
        foreach (var item in SkyRoof.Remote.Dsp.TelemetryFrameFields.Coverage())
            list.Items.Add(new ListViewItem([item.Parser, item.Norad, item.Layouts, RemoteUi.Text(item.Evidence)]));
        window.Controls.Add(list);
        window.ShowDialog(this);
    }

    private void Export()
    {
        if (Selected() is not { } entry) return;
        using var dialog = new SaveFileDialog { FileName = Path.GetFileName(entry.Path), Filter = "Telemetry definition|*.json" };
        if (dialog.ShowDialog(this) == DialogResult.OK) File.Copy(entry.Path, dialog.FileName, overwrite: true);
    }
}
