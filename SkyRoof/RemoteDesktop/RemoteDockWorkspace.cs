using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof.RemoteDesktop;

// Reuse the original MainForm's docking library and theme. All content
// still belongs to the same StationIpcForm/StationIpcClient lifetime.
internal sealed class RemoteDockWorkspace : UserControl
{
    private readonly DockPanel host = new() { Dock = DockStyle.Fill, ShowAutoHideContentOnHover = false,
        DocumentStyle = DocumentStyle.DockingWindow };
    private readonly MenuStrip menu = new() { Dock = DockStyle.Top };
    private readonly List<RemoteDockPane> panes = [];
    private bool opened;
    private readonly UiSettings presentation = new();
    private readonly string? layoutFile;
    private readonly Dictionary<RemoteDockPane, UniformControlScale> scalers = new();

    internal IReadOnlyList<RemoteDockPane> Panes => panes;

    internal RemoteDockWorkspace(IEnumerable<TabPage> pages, string? layoutFile = null)
    {
        this.layoutFile = layoutFile;
        Dock = DockStyle.Fill;
        host.Theme = Theme.Mode switch
        {
            ThemeMode.GitHubLight => new GitHubLightDockTheme(),
            ThemeMode.GitHubDark => new GitHubDarkDockTheme(),
            ThemeMode.Dark => new VS2015DarkTheme(),
            _ => Theme.IsDark ? new VS2015DarkTheme() : new PinkBlueLightDockTheme()
        };
        var view = new ToolStripMenuItem("VIEW");
        menu.Items.Add(view);
        foreach (var page in pages)
        {
            var pane = new RemoteDockPane(page);
            panes.Add(pane);
            var item = new ToolStripMenuItem(pane.LayoutKey[7..]);
            item.Click += (_, _) => pane.Show(host, DockState.Document);
            view.DropDownItems.Add(item);
        }
        var layout = new ToolStripMenuItem("LAYOUT");
        var save = new ToolStripMenuItem("SAVE LAYOUT");
        save.Click += (_, _) => SaveLayout();
        layout.DropDownItems.Add(save);
        var all = new ToolStripMenuItem("SHOW ALL PANELS");
        all.Click += (_, _) => ShowAllPanels();
        layout.DropDownItems.Add(all);
        foreach (int percent in new[] { 75, 85, 100, 110, 125 })
        {
            var item = new ToolStripMenuItem($"{percent}%");
            item.Click += (_, _) => ApplyScale(percent);
            layout.DropDownItems.Add(item);
        }
        menu.Items.Add(layout);
        Controls.Add(host);
        Controls.Add(menu);
        RemoteUi.BindMenu(this, menu.Items);
        menu.Items.Add(RemoteUi.LanguageMenu(this));
    }

    internal void AddSettingsAction(Func<Task> action, Func<Func<Task>, Task> run)
    {
        var item = new ToolStripMenuItem("SETTINGS");
        item.Click += async (_, _) => await run(action);
        menu.Items.Add(item);
        RemoteUi.BindCaption(this, () => item.Text, text => item.Text = text);
    }

    internal void OpenInitialLayout()
    {
        if (opened) return;
        opened = true;
        if (layoutFile is not null && File.Exists(layoutFile))
        {
            try
            {
                var saved = System.Text.Json.JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(layoutFile));
                if (saved is not null)
                {
                    presentation.DockingLayoutString = saved.DockingLayoutString;
                    presentation.DockScalePercent = saved.DockScalePercent;
                    if (presentation.RestoreDockingLayout(host, FindPane))
                    {
                        ApplyScale(presentation.DockScalePercent);
                        return;
                    }
                }
            }
            catch (Exception error) when (error is IOException or System.Xml.XmlException or
                System.Text.Json.JsonException or InvalidOperationException or ArgumentException or FormatException)
            { Serilog.Log.Warning(error, "Remote workspace layout could not be restored"); }
        }
        ShowAllPanels();
        if (panes.Count > 0) panes[0].Activate();
    }

    private IDockContent? FindPane(string key) =>
        panes.FirstOrDefault(pane => pane.LayoutKey == key);

    private void ShowAllPanels()
    {
        foreach (var pane in panes)
            if (pane.DockPanel is null || pane.IsHidden) pane.Show(host, DockState.Document);
    }

    private void ApplyScale(int percent)
    {
        presentation.DockScalePercent = Math.Clamp(percent, 75, 125);
        foreach (var pane in panes)
        {
            if (!scalers.TryGetValue(pane, out var scaler))
            {
                if (presentation.DockScalePercent == 100) continue;
                scaler = new UniformControlScale(pane, scaleRootBounds: false);
                scalers.Add(pane, scaler);
            }
            scaler.Apply(presentation.DockScalePercent / 100f);
        }
    }

    private void SaveLayout()
    {
        if (layoutFile is null) return;
        string temporary = layoutFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            presentation.StoreDockingLayout(host);
            string? directory = Path.GetDirectoryName(layoutFile);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(temporary, System.Text.Json.JsonSerializer.Serialize(presentation));
            File.Move(temporary, layoutFile, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { MessageBox.Show(this, error.Message, RemoteUi.Text("Save workspace layout")); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var pane in panes)
                if (!pane.IsDisposed) pane.Dispose();
            foreach (var scaler in scalers.Values) scaler.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class RemoteDockPane : DockContent
{
    internal string LayoutKey { get; }
    protected override string GetPersistString() => LayoutKey;

    internal RemoteDockPane(TabPage page)
    {
        LayoutKey = "remote:" + page.Text;
        Text = page.Text;
        TabText = page.Text;
        HideOnClose = true;
        DockAreas = DockAreas.Document | DockAreas.DockLeft | DockAreas.DockRight |
            DockAreas.DockTop | DockAreas.DockBottom | DockAreas.Float;
        foreach (var child in page.Controls.Cast<Control>().ToArray())
            Controls.Add(child);
        page.Dispose();
        RemoteUi.BindTree(this);
        RemoteUi.BindCaption(this, () => TabText, text => TabText = text);
    }
}
