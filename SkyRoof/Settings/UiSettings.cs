using System.Text;
using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof
{
  public class UiSettings
  {
    public Size MainWindowSize { get; set; }
    public Point MainWindowLocation { get; set; }
    // Legacy settings (0) have no known DPI and retain their original size.
    public int MainWindowDpi { get; set; }
    // 75–125%; the toolbar uniformly scales down further when necessary to fit.
    public int ToolbarScalePercent { get; set; } = 100;
    public int DockScalePercent { get; set; } = 100;
    public string? DockingLayoutString { get; set; }
    public bool ClockUtcMode { get; set; }
    // Persisted UI presentation preference, independent of radio settings.
    // Old Settings.json files without this field retain the Chinese default.
    public UiLanguage Language { get; set; } = UiLanguage.SimplifiedChinese;

    // applied on startup, selected in the Tools | Theme menu. Not shown in the settings dialog,
    // so it carries no DisplayName/Description attributes
    public ThemeMode Theme { get; set; } = ThemeMode.Light;
    public SatelliteGroupsFormSettings SatelliteGroupsForm { get; set; } = new();
    public SatelliteDetailsFormSettings SatelliteDetailsForm { get; set; } = new();
    public SatelliteDetailsPanelSettings SatelliteDetailsPanel { get; set; } = new();
    public SatellitePassesPanelSettings SatellitePassesPanel { get; set; } = new();
    public string DefaultDockingString => Encoding.UTF8.GetString(Properties.Resources.default_docking);

    // column widths of Details-view ListViews, keyed by a caller-supplied name so the same
    // control's widths are saved when its panel/form closes and restored when it is recreated
    public Dictionary<string, int[]> ListViewColumnWidths { get; set; } = new();

    public void SaveColumnWidths(string key, ListView listView)
    {
      ListViewColumnWidths[key] = listView.Columns.Cast<ColumnHeader>().Select(c => c.Width).ToArray();
    }

    public void RestoreColumnWidths(string key, ListView listView)
    {
      if (!ListViewColumnWidths.TryGetValue(key, out var widths)) return;
      int count = Math.Min(widths.Length, listView.Columns.Count);
      for (int i = 0; i < count; i++) listView.Columns[i].Width = widths[i];
    }

    // width of the label column of PropertyGrids, keyed by a caller-supplied name
    public Dictionary<string, int> PropertyGridLabelWidths { get; set; } = new();

    public void SavePropertyGridLabelWidth(string key, PropertyGrid grid)
    {
      int width = VE3NEA.PropertyGridEx.GetLabelWidth(grid);
      if (width > 0) PropertyGridLabelWidths[key] = width;
    }

    public void RestorePropertyGridLabelWidth(string key, PropertyGrid grid)
    {
      if (PropertyGridLabelWidths.TryGetValue(key, out int width))
        VE3NEA.PropertyGridEx.SetLabelWidth(grid, width);
    }

    public void StoreWindowPosition(Form form)
    {
      MainWindowDpi = form.DeviceDpi;
      if (form.WindowState == FormWindowState.Normal)
      {
        MainWindowLocation = form.Location;
        MainWindowSize = form.Size;
      }
      else
      {
        MainWindowLocation = form.RestoreBounds.Location;
        MainWindowSize = form.RestoreBounds.Size;
      }
    }
    // Restore the full window at a consistent physical size relative to fonts
    // after the desktop's DPI changes. Keep screen coordinates untouched: a
    // virtual desktop can span monitors with different origins and scales.
    internal static Size ScaleWindowSizeForDpi(Size stored, int storedDpi, int currentDpi)
    {
      if (storedDpi <= 0 || currentDpi <= 0 || storedDpi == currentDpi)
        return stored;

      double factor = (double)currentDpi / storedDpi;
      return new Size(
        (int)Math.Round(stored.Width * factor, MidpointRounding.AwayFromZero),
        (int)Math.Round(stored.Height * factor, MidpointRounding.AwayFromZero));
    }

    public void RestoreWindowPosition(Form form)
    {
      if (MainWindowSize.Width > 0 && MainWindowSize.Height > 0)
      {
        form.StartPosition = FormStartPosition.Manual;
        var requested = new Rectangle(
          MainWindowLocation,
          ScaleWindowSizeForDpi(MainWindowSize, MainWindowDpi, form.DeviceDpi));
        form.Bounds = UiMonitorPlacement.KeepWindowVisible(requested,
          Screen.AllScreens.Select(screen => screen.WorkingArea).ToArray());
      }
    }

    internal void StoreDockingLayout(DockPanel dockHost)
    {
      using (var stream = new MemoryStream())
      {
        dockHost.SaveAsXml(stream, Encoding.UTF8);
        DockingLayoutString = Encoding.UTF8.GetString(stream.ToArray());
      }
    }

    internal bool RestoreDockingLayout(MainForm form)
    {
      return RestoreDockingLayout(form.DockHost, form.MakeDockContentFromPersistString);
    }

    internal bool RestoreDockingLayout(DockPanel dockHost, DeserializeDockContent deserialize)
    {
      if (string.IsNullOrEmpty(DockingLayoutString)) return false;
      using var stream = new MemoryStream(Encoding.UTF8.GetBytes(DockingLayoutString));
      dockHost.LoadFromXml(stream, deserialize);
      return true;
    }

    internal void ResetDockingLayout(MainForm form)
    {
      form.ctx.ClosePanels();
      DockingLayoutString = DefaultDockingString;
      RestoreDockingLayout(form);
    }
  }
  

  public class SatellitePassesPanelSettings
  {
    public int RadioButtoIndex { get; set; }
  }

  public class SatelliteDetailsPanelSettings
  {
    public int SplitterDistance { get; set; } = -1;
  }

  public class SatelliteDetailsFormSettings
  {
    public Size Size { get; set; }
    public int SplitterDistance { get; set; } = -1;
  }

  public class SatelliteGroupsFormSettings
  {
    public Size Size { get; set; }
  }
}
