namespace SkyRoof
{
  // Camera preferences are local display controls, not CI-V commands.
  internal static class IcomScope3DMenu
  {
    internal static void Populate(ToolStripItemCollection items, IcomScope3DCamera camera,
      Action<IcomScope3DCamera> apply)
    {
      string T(string zh, string en) => SettingsLanguage.Text(zh, en);
      var angle = new ToolStripMenuItem(T("观察俯角", "Elevation"));
      foreach (int degrees in new[] { 15, 25, 34, 45, 60, 75, 90 })
      {
        var item = new ToolStripMenuItem(degrees == 90 ? T("90° · 俯视", "90° · Top-down") : $"{degrees}°")
        { Checked = Math.Abs(camera.Elevation - degrees) < 0.5f };
        item.Click += (_, _) => apply(camera with { Elevation = degrees });
        angle.DropDownItems.Add(item);
      }
      items.Add(angle);
      var scale = new ToolStripMenuItem(T("纵向比例", "Vertical scale"));
      foreach (int percent in new[] { 25, 40, 65, 80, 100, 120 })
      {
        var item = new ToolStripMenuItem($"{percent}%") { Checked = Math.Abs(camera.Height * 100 - percent) < 0.5f };
        item.Click += (_, _) => apply(camera with { Height = percent / 100f });
        scale.DropDownItems.Add(item);
      }
      items.Add(scale);
      var style = new ToolStripMenuItem(T("曲面样式", "Surface style"));
      foreach (var (value, caption) in new[]
      {
        (IcomScopeSurfaceStyle.Solid, T("实体曲面", "Solid surface")),
        (IcomScopeSurfaceStyle.Wireframe, T("网格", "Wireframe")),
        (IcomScopeSurfaceStyle.Ridges, T("线框瀑布", "Ridges"))
      })
      {
        var item = new ToolStripMenuItem(caption) { Checked = camera.Style == value };
        item.Click += (_, _) => apply(camera with { Style = value });
        style.DropDownItems.Add(item);
      }
      items.Add(style);
      items.Add(T("恢复频率预对齐视角", "Restore frequency-aligned view"), null, (_, _) => apply(camera.AlignedView()));
      items.Add(T("正交俯视", "Orthographic top-down"), null, (_, _) => apply(camera.AlignedView(90)));
      items.Add(T("恢复默认视角", "Reset camera"), null, (_, _) => apply(IcomScope3DCamera.Default));
    }

    internal static void RefreshModes(ComboBox box, IcomScopeDisplayMode mode)
    {
      box.Items.Clear();
      box.Items.AddRange(Enum.GetValues<IcomScopeDisplayMode>()
        .Select(value => (object)IcomLanSpectrumView.DisplayModeLabel(value)).ToArray());
      box.SelectedIndex = Enum.IsDefined(mode) ? (int)mode : 0;
    }
  }
}
