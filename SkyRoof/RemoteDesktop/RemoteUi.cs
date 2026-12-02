using System.Text.Json;

namespace SkyRoof.RemoteDesktop;

// UI only: never translate request values, identifiers, text input or raw log data.
internal static class RemoteUi
{
    private static readonly Dictionary<string, Dictionary<string, string>> Catalog = LoadCatalog();
    private static string Preference => Path.Combine(VE3NEA.Utils.GetUserDataFolder(), "RemoteLanguage.txt");
    internal static UiLanguage Language => UiLocalizationService.Current;

    private static Dictionary<string, Dictionary<string, string>> LoadCatalog()
    {
        using var resource = typeof(RemoteUi).Assembly.GetManifestResourceStream("SkyRoof.Remote.UiCatalog.json")
            ?? throw new InvalidOperationException("Remote UI translation catalog is missing.");
        return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(resource)
            ?? throw new InvalidDataException("Remote UI catalog is empty.");
    }

    internal static string Text(string source)
    {
        var table = Catalog[Language == UiLanguage.SimplifiedChinese ? "zh" : "en"];
        return table.TryGetValue(source, out var value) ? value : source;
    }

    private static readonly HashSet<Control> BoundControls = new();
    private static readonly KeyValuePair<string, string>[] StatusPrefixes =
        Catalog["prefixZh"].OrderByDescending(pair => pair.Key.Length).ToArray();

    internal static string Status(string source)
    {
        string exact = Text(source);
        if (exact != source || Language != UiLanguage.SimplifiedChinese) return exact;
        foreach (var pair in StatusPrefixes)
            if (source.StartsWith(pair.Key, StringComparison.Ordinal))
                return pair.Value + source[pair.Key.Length..];
        return source;
    }

    private static void BindControlCaption(Control control)
    {
        if (!BoundControls.Add(control)) return;
        string source = control.Text;
        bool applying = false;
        void Refresh()
        {
            applying = true;
            try { control.Text = Status(source); }
            finally { applying = false; }
        }
        control.TextChanged += (_, _) =>
        {
            if (applying) return;
            source = control.Text;
            Refresh();
        };
        control.Disposed += (_, _) => BoundControls.Remove(control);
        UiLocalizationService.Bind(control, Refresh);
    }

    internal static void Initialize()
    {
        try
        {
            if (File.Exists(Preference) && Enum.TryParse<UiLanguage>(File.ReadAllText(Preference), out var saved) &&
                Enum.IsDefined(saved))
            {
                UiLocalizationService.Apply(saved);
                return;
            }
            if (File.Exists(Settings.GetFileName()))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(Settings.GetFileName()));
                if (document.RootElement.TryGetProperty("Ui", out var ui) &&
                    ui.TryGetProperty("Language", out var value) &&
                    Enum.TryParse<UiLanguage>(value.ToString(), out var language) && Enum.IsDefined(language))
                    UiLocalizationService.Apply(language);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { Serilog.Log.Warning(error, "Could not load remote UI language preference"); }
    }

    internal static void Switch(UiLanguage language)
    {
        UiLocalizationService.Apply(language);
        try
        {
            Directory.CreateDirectory(VE3NEA.Utils.GetUserDataFolder());
            File.WriteAllText(Preference, language.ToString());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Serilog.Log.Warning(error, "Could not save remote UI language preference"); }
    }

    internal static ToolStripMenuItem LanguageMenu(Control owner)
    {
        var menu = new ToolStripMenuItem();
        var english = new ToolStripMenuItem("English");
        var chinese = new ToolStripMenuItem("简体中文");
        english.Click += (_, _) => Switch(UiLanguage.English);
        chinese.Click += (_, _) => Switch(UiLanguage.SimplifiedChinese);
        menu.DropDownItems.AddRange(new ToolStripItem[] { english, chinese });
        UiLocalizationService.Bind(owner, () =>
        {
            menu.Text = Text("Language");
            english.Checked = Language == UiLanguage.English;
            chinese.Checked = Language == UiLanguage.SimplifiedChinese;
        });
        return menu;
    }

    internal static ComboBox LanguageSelector()
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
        box.Items.AddRange(["English", "简体中文"]);
        UiLocalizationService.Bind(box, () => box.SelectedIndex = Language == UiLanguage.English ? 0 : 1);
        box.SelectionChangeCommitted += (_, _) => Switch(box.SelectedIndex == 0 ? UiLanguage.English : UiLanguage.SimplifiedChinese);
        return box;
    }

    // Stop overwriting a label when runtime code changes its caption.
    internal static void BindCaption(Control owner, Func<string> read, Action<string> write)
    {
        string source = read();
        if (!Catalog["zh"].ContainsKey(source) && !Catalog["en"].ContainsKey(source)) return;
        string previous = source;
        UiLocalizationService.Bind(owner, () =>
        {
            if (read() != previous) return;
            previous = Text(source);
            write(previous);
        });
    }

    internal static void BindTree(Control root)
    {
        if (root is Label or ButtonBase or GroupBox or Form or TabPage)
            BindControlCaption(root);
        if (root is ListView list)
            foreach (ColumnHeader header in list.Columns)
                BindCaption(list, () => header.Text, value => header.Text = value);
        if (root is DataGridView grid)
            foreach (DataGridViewColumn column in grid.Columns)
                BindCaption(grid, () => column.HeaderText, value => column.HeaderText = value);
        if (root is ToolStrip strip) BindMenu(strip, strip.Items);
        if (root.ContextMenuStrip is ContextMenuStrip context) BindMenu(context, context.Items);
        foreach (Control child in root.Controls) BindTree(child);
    }

    internal static void BindMenu(Control owner, ToolStripItemCollection items)
    {
        foreach (ToolStripItem item in items)
        {
            BindCaption(owner, () => item.Text, value => item.Text = value);
            if (item is ToolStripDropDownItem dropdown) BindMenu(owner, dropdown.DropDownItems);
        }
    }
}

internal class RemoteLocalizedForm : Form
{
    protected override void OnLoad(EventArgs e)
    {
        RemoteUi.BindTree(this);
        base.OnLoad(e);
    }
}
