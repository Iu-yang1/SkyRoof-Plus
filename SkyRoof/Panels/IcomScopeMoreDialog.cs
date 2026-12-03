namespace SkyRoof
{
  internal sealed class IcomScopeMoreDialog : Form
  {
    private readonly ScopeUiColors colors = ScopeUiColors.Current;
    private readonly TableLayoutPanel settings;
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private static string T(string zh,string en) => SettingsLanguage.Text(zh,en);

    internal IcomScopeMoreDialog()
    {
      Text = T("频谱设置 · MORE", "Spectrum controls · MORE");
      StartPosition = FormStartPosition.Manual;
      ShowInTaskbar = false;
      FormBorderStyle = FormBorderStyle.Sizable;
      MinimizeBox = false;
      MaximizeBox = false;
      AutoScaleMode = AutoScaleMode.Dpi;
      ClientSize = new Size(570,600);
      MinimumSize = new Size(330,260);
      BackColor = colors.Background;
      ForeColor = colors.Text;

      var root = new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=2, Padding=new Padding(12) };
      root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
      root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
      settings = AddPage(T("频谱设置", "Spectrum settings"));
      var help = AddPage(T("操作帮助", "Controls help"));
      foreach (var (key, description) in IcomScopeMoreHelp.Rows)
        AddRow(help,key,new Label { Text=description, AutoSize=true, Dock=DockStyle.Fill,
          Margin=new Padding(3,6,3,6) });
      root.Controls.Add(tabs,0,0);
      var actions=new FlowLayoutPanel { Dock=DockStyle.Fill, AutoSize=true, FlowDirection=FlowDirection.RightToLeft };
      var close=MakeButton(T("关闭", "Close"));
      close.DialogResult=DialogResult.OK;
      CancelButton=close;
      actions.Controls.Add(close);
      root.Controls.Add(actions,0,1);
      Controls.Add(root);
    }

    private TableLayoutPanel AddPage(string caption)
    {
      var page=new TabPage(caption) { BackColor=colors.Background, ForeColor=colors.Text, AutoScroll=true };
      var table=new TableLayoutPanel { Dock=DockStyle.Top, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink,
        ColumnCount=2, Padding=new Padding(10), GrowStyle=TableLayoutPanelGrowStyle.AddRows };
      table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,46));
      table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,54));
      page.Controls.Add(table);
      tabs.TabPages.Add(page);
      return table;
    }

    internal DialogResult ShowCentered(Form owner)
    {
      var screen=Screen.FromControl(owner);
      var bounds=owner.RectangleToScreen(owner.ClientRectangle);
      // A borderless fullscreen window may intentionally cover the taskbar.
      var area=owner.FormBorderStyle==FormBorderStyle.None ? screen.Bounds : screen.WorkingArea;
      Bounds=CenteredBounds(bounds,area,Size);
      return ShowDialog(owner);
    }

    internal static Rectangle CenteredBounds(Rectangle owner,Rectangle screen,Size requested)
    {
      int width=Math.Min(requested.Width,screen.Width), height=Math.Min(requested.Height,screen.Height);
      int x=Math.Clamp(owner.Left+(owner.Width-width)/2,screen.Left,screen.Right-width);
      int y=Math.Clamp(owner.Top+(owner.Height-height)/2,screen.Top,screen.Bottom-height);
      return new Rectangle(x,y,width,height);
    }

    private static void AddRow(TableLayoutPanel table,string caption,Control control)
    {
      int row=table.RowCount++;
      table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
      table.Controls.Add(new Label { Text=caption, AutoSize=true, Dock=DockStyle.Fill,
        TextAlign=ContentAlignment.MiddleLeft, Margin=new Padding(3,6,3,6) },0,row);
      table.Controls.Add(control,1,row);
    }

    private void AddWide(Control control)
    {
      int row=settings.RowCount++;
      settings.RowStyles.Add(new RowStyle(SizeType.AutoSize));
      settings.Controls.Add(control,0,row);
      settings.SetColumnSpan(control,2);
    }

    internal void AddSection(string text) => AddWide(new Label { Text=text, AutoSize=true,
      ForeColor=colors.Accent, Margin=new Padding(3,14,3,6) });
    internal void AddNote(string text) => AddWide(new Label { Text=text, AutoSize=true,
      MaximumSize=new Size(440,0), ForeColor=colors.Muted, Margin=new Padding(3,4,3,8) });

    private Button MakeButton(string caption)
    {
      var button=new Button { Text=caption, AutoSize=true, MinimumSize=new Size(84,30),
        FlatStyle=FlatStyle.Flat, BackColor=colors.Surface, ForeColor=colors.Text };
      button.FlatAppearance.BorderColor=colors.Border;
      return button;
    }

    internal void AddAction(string caption,Action apply,bool enabled=true)
    {
      var button=MakeButton(caption);
      button.Dock=DockStyle.Top;
      button.Enabled=enabled;
      button.Click+=(_,_)=>apply();
      AddWide(button);
    }

    internal void AddToggle(string caption,bool value,Action<bool> apply)
    {
      var box=new CheckBox { Checked=value, AutoSize=true, Dock=DockStyle.Fill };
      box.CheckedChanged+=(_,_)=>apply(box.Checked);
      AddRow(settings,caption,box);
    }

    private ComboBox AddChoice(string caption,object[] values,int selected,Action<int> apply)
    {
      var box=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList, Dock=DockStyle.Top,
        BackColor=colors.Surface, ForeColor=colors.Text };
      box.Items.AddRange(values);
      box.SelectedIndex=selected;
      box.SelectedIndexChanged+=(_,_)=> { if(box.SelectedIndex>=0) apply(box.SelectedIndex); };
      AddRow(settings,caption,box);
      return box;
    }

    internal void AddToolbarChoice(string caption,ComboBox source)
    {
      var box=AddChoice(caption,source.Items.Cast<object>().ToArray(),source.SelectedIndex,
        index=>source.SelectedIndex=index);
      box.Enabled=source.Enabled;
    }

    internal NumericUpDown AddNumber(string caption,int value,(int Min,int Max) range,Action<int> apply)
    {
      var number=new NumericUpDown { Minimum=range.Min, Maximum=range.Max,
        Value=Math.Clamp(value,range.Min,range.Max), Dock=DockStyle.Top,
        BackColor=colors.Surface, ForeColor=colors.Text };
      number.ValueChanged+=(_,_)=>apply((int)number.Value);
      AddRow(settings,caption,number);
      return number;
    }

    internal void AddCameraEditor(IcomScope3DCamera initial,Action<IcomScope3DCamera> apply)
    {
      var camera=initial;
      bool updating=false;
      void Change(IcomScope3DCamera value)
      {
        if(updating) return;
        camera=value.Normalize();
        apply(camera);
      }
      var az=AddNumber(T("水平观察角 (°)", "Azimuth (°)"),(int)Math.Round(camera.Azimuth),(-80,80),
        value=>Change(camera with { Azimuth=value }));
      var el=AddNumber(T("观察俯角 (°)", "Elevation (°)"),(int)Math.Round(camera.Elevation),(10,90),
        value=>Change(camera with { Elevation=value }));
      var height=AddNumber(T("纵向比例 (%)", "Vertical scale (%)"),(int)Math.Round(camera.Height*100),(20,120),
        value=>Change(camera with { Height=value/100f }));
      var style=AddChoice(T("曲面样式", "Surface style"),new object[] {
        T("实体曲面","Solid surface"), T("网格","Wireframe"),T("线框瀑布","Ridges") },
        (int)camera.Style,value=>Change(camera with { Style=(IcomScopeSurfaceStyle)value }));
      void Reset(IcomScope3DCamera value)
      {
        Change(value);
        updating=true;
        try
        {
          az.Value=(int)Math.Round(camera.Azimuth);
          el.Value=(int)Math.Round(camera.Elevation);
          height.Value=(int)Math.Round(camera.Height*100);
          style.SelectedIndex=(int)camera.Style;
        }
        finally { updating=false; }
      }
      AddAction(T("恢复频率预对齐视角", "Restore frequency-aligned view"),()=>Reset(camera.AlignedView()));
      AddAction(T("正交俯视", "Orthographic top-down"),()=>Reset(camera.AlignedView(90)));
      AddAction(T("恢复默认视角", "Reset camera"),()=>Reset(IcomScope3DCamera.Default));
    }
  }
}
