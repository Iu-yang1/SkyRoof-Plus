using System.Data;
using Serilog;
using VE3NEA;
using WeifenLuo.WinFormsUI.Docking;
using static System.Windows.Forms.VisualStyles.VisualStyleElement;

namespace SkyRoof
{
  public partial class GroupViewPanel : DockContent
  {
    public class ItemData
    {
      public SatnogsDbSatellite Sat;
      public SatellitePass? Pass;
      public SatellitePass? TooltipPass;
      public string[]? TooltipLines;
      public DateTime LastTooltipUtc;
      public bool TooltipPending;
      public ItemData(SatnogsDbSatellite sat) { Sat = sat; }
    }

    protected readonly Context ctx;
    private int SortColumn = 2;
    public ListViewItem[] Items;
    // shared, so we don't leak a GDI font handle per item on every rebuild
    private Font BoldFont, StrikeoutFont;
    // sat the context menu was opened on, captured at Opening time (see SatelliteDetailsMNU_Click)
    private SatnogsDbSatellite? ContextMenuSat;
    // A separate AMSAT-icon tooltip must not replace the list's native pass tooltip.
    private System.Windows.Forms.ToolTip? AmsatToolTip;
    private System.Windows.Forms.Timer? AmsatToolTipTimer;
    private ListViewItem? AmsatToolTipItem;
    private static readonly SemaphoreSlim TooltipWorkers = new(2, 2);



    public GroupViewPanel()
    {
      InitializeComponent();
    }

    public GroupViewPanel(Context ctx)
    {
      Log.Information("Creating GroupViewPanel");
      this.ctx = ctx;
      InitializeComponent();

      // match the list's native item tooltip: visual-styled in the light theme,
      // repainted in the dark one (see ListViewEx.ThemeTooltip)
      var componentContainer = components ??= new System.ComponentModel.Container();
      AmsatToolTip = Theme.IsDark ? new ToolTipEx(componentContainer) : new System.Windows.Forms.ToolTip(componentContainer);
      AmsatToolTipTimer = new System.Windows.Forms.Timer(componentContainer) { Interval = AmsatToolTip.InitialDelay };
      AmsatToolTipTimer.Tick += AmsatToolTipTimer_Tick;
      listView1.MouseMove += listView1_MouseMove;
      listView1.MouseLeave += listView1_MouseLeave;

      this.ctx.GroupViewPanel = this;
      this.ctx.Presentation.SetPanelOpen(DesktopPanel.GroupView, true);
      ctx.Settings.Ui.RestoreColumnWidths("GroupViewPanel", listView1);
      LoadGroup();
    }

    private void GroupViewPanel_FormClosing(object sender, FormClosingEventArgs e)
    {
      Log.Information("Closing GroupViewPanel");
      ctx.GroupViewPanel = null;
      ctx.Presentation.SetPanelOpen(DesktopPanel.GroupView, false);
      ctx.Settings.Ui.SaveColumnWidths("GroupViewPanel", listView1);
    }

    internal void RefreshLocalizedUi()
    {
      // Refresh labels in place; do not regenerate pass predictions or reorder
      // the existing list just because the display language changed.
      var group = ctx.Settings.Satellites.SatelliteGroups
        .FirstOrDefault(g => g.Id == ctx.Settings.Satellites.SelectedGroupId);
      if (group != null)
        GroupNameLabel.Text = UiLocalizationService.Format("GroupView.GroupName", group.Name);
      foreach (ListViewItem item in listView1.Items)
      {
        if (item.Tag is not ItemData data) continue;
        if (data.Pass == null)
          item.SubItems[2].Text = UiLocalizationService.Get("GroupView.Unavailable");
        else if (data.Pass.StartTime <= DateTime.UtcNow &&
                 data.Pass.EndTime >= DateTime.UtcNow)
          item.SubItems[2].Text = UiLocalizationService.Get("GroupView.Now");
      }
    }

    public void LoadGroup()
    {
      // select group or default
      var sett = ctx.Settings.Satellites;
      var group = sett.SatelliteGroups.First(g => g.Id == sett.SelectedGroupId);
      Items = group.SatelliteIds.Select(id => ItemFromSat(ctx.SatnogsDb.GetSatellite(id))).ToArray();
      ShowAmsatStatuses();

      PopulateListView();

      ShowSelectedSat();
      GroupNameLabel.Text = UiLocalizationService.Format("GroupView.GroupName", group.Name);
    }

    // fill the (non-virtual) list from the Items array, preserving its order
    private void PopulateListView()
    {
      listView1.BeginUpdate();
      listView1.Items.Clear();
      listView1.Items.AddRange(Items);
      listView1.EndUpdate();
    }

    private ListViewItem ItemFromSat(SatnogsDbSatellite sat)
    {
      var item = new ListViewItem([
        sat.name,
        sat.norad_cat_id?.ToString() ?? "",
        "",
        "",
        ]);

      item.Tag = new ItemData(sat);
      item.ToolTipText = sat.GetTooltipText();

      if (sat.Transmitters.Any(t => t.IsUhf() && t.HasUplink())) item.BackColor = Theme.UhfTint;
      else if (sat.Transmitters.Any(t => t.IsVhf() && t.HasUplink())) item.BackColor = Theme.VhfTint;

      BoldFont ??= new Font(listView1.Font, FontStyle.Bold);
      StrikeoutFont ??= new Font(listView1.Font, FontStyle.Strikeout);

      if (sat.Flags.HasFlag(SatelliteFlags.Ham)) item.Font = BoldFont;
      item.ForeColor = Theme.RowText(!sat.IsAlive());
      if (sat.IsAlive() && sat.Tle == null) item.Font = StrikeoutFont;

      return item;
    }

    public void ShowSelectedSat()
    {
      var selectedSat = ctx.SatelliteSelector.SelectedSatellite;

      foreach (var item in Items)
        item.StateImageIndex = ((ItemData)item.Tag!).Sat == selectedSat ? 0 : -1;

      listView1.SelectedIndices.Clear();
      listView1.Invalidate();
    }

    public void ShowAmsatStatuses()
    {
      if (!ctx.Settings.Amsat.Enabled)
      {
        listView1.SmallImageList = null;
        return;
      }

      listView1.SmallImageList = imageList1;
      var loader = ctx.AmsatStatusLoader;

      foreach (var item in Items)
      {
        int? norad_id = ((ItemData)item.Tag!).Sat.norad_cat_id;
        bool? status = norad_id == null ? null : loader.IsActive(norad_id.Value);

        if (status != null)
          item.ImageIndex = status.Value ? 1 : 2;
        else
          item.ImageIndex = -1;
      }
    }

    private string MakeAmsatTooltip(SatnogsDbSatellite sat)
    {
      if (sat.norad_cat_id == null ||
        !ctx.AmsatStatusLoader.Statuses.TryGetValue(sat.norad_cat_id.Value, out var statuses)) return "";

      var active = statuses.Where(s => s.Active).OrderByDescending(s => s.LatestTime).ToArray();
      if (active.Length == 0) return "No transmitters reported active";

      var now = DateTime.UtcNow;
      var lines = active.Select(s =>
        $"{s.Mode}:  {Utils.TimespanToString(now - s.LatestTime, false)} ago,  " +
        $"{s.ActiveCount} report{(s.ActiveCount == 1 ? "" : "s")}");

      return $"Reported active:\n{string.Join("\n", lines)}";
    }

    public void UpdatePassTimes()
    {
      var now = DateTime.UtcNow;
      bool changed = false;

      foreach (var item in Items)
      {
        var data = item.Tag as ItemData;
        if (data.Pass == null || data.Pass.EndTime < now)
        {
          // re-sort only when the next-pass orbit number actually changes,
          // so satellites with no upcoming pass (Pass stays null) don't force a sort every second
          int? oldOrbit = data.Pass?.OrbitNumber;
          data.Pass = ctx.HamPasses.GetNextPassCached(data.Sat);
          if (data.Pass?.OrbitNumber != oldOrbit) changed = true;
        }

        if (data.Pass == null)
        {
          item.SubItems[2].Text = UiLocalizationService.Get("GroupView.Unavailable");
          item.SubItems[3].Text = "";
        }
        else if (data.Pass.StartTime < now)
        {
          item.SubItems[2].Text = UiLocalizationService.Get("GroupView.Now");
          item.SubItems[3].Text = $"{Math.Round(data.Pass.MaxElevation)}°";
        }
        else
        {
          item.SubItems[2].Text = $"{Utils.TimespanToString(data.Pass.StartTime - now)}";
          item.SubItems[3].Text = $"{Math.Round(data.Pass.MaxElevation)}°";
        }

        if (data.Pass == null)
        {
          data.TooltipPass = null;
          data.TooltipLines = null;
        }
        else if (!data.TooltipPending &&
                 (!ReferenceEquals(data.TooltipPass, data.Pass) ||
                  now - data.LastTooltipUtc >= TimeSpan.FromSeconds(15)))
        {
          data.TooltipPass = data.Pass;
          data.TooltipPending = true;
          UpdatePassTooltipAsync(item, data, data.Pass).DoNotAwait();
        }
        item.ToolTipText = $"{data.Sat.GetTooltipText()}\n\n{string.Join("\n", data.TooltipLines ?? [])}";
      }

      // only auto-sort while the list is ordered by the Next Pass column
      if (changed && SortColumn == 2) SortItems();
      listView1.Invalidate();
    }

    private async Task UpdatePassTooltipAsync(
      ListViewItem item, ItemData data, SatellitePass pass)
    {
      try
      {
        var lines = await Task.Run(async () =>
        {
          await TooltipWorkers.WaitAsync().ConfigureAwait(false);
          try { return pass.GetTooltipText(false); }
          finally { TooltipWorkers.Release(); }
        });
        if (IsDisposed || Disposing || !ReferenceEquals(data.Pass, pass))
          return;
        data.TooltipLines = lines;
        data.LastTooltipUtc = DateTime.UtcNow;
        item.ToolTipText = $"{data.Sat.GetTooltipText()}\n\n{string.Join("\n", lines)}";
      }
      catch (Exception ex)
      {
        Log.Warning(ex, "Group satellite pass tooltip prediction failed.");
      }
      finally
      {
        data.TooltipPending = false;
      }
    }

    private void SortItems()
    {
      switch (SortColumn)
      {
        case 0: Items = Items.OrderBy(item => item.Text).ToArray(); break;
        case 1: Items = Items.OrderBy(item => ((ItemData)item.Tag!).Sat.norad_cat_id).ToArray(); break;
        case 2: Items = Items.OrderBy(item => ((ItemData)item.Tag!).Pass?.StartTime ?? DateTime.MaxValue).ToArray(); break;
        case 3: Items = Items.OrderBy(item => ((ItemData)item.Tag!).Pass?.MaxElevation).ToArray(); break;
      }

      PopulateListView();
    }




    //----------------------------------------------------------------------------------------------
    //                                        events
    //----------------------------------------------------------------------------------------------
    private void listView1_ColumnClick(object sender, ColumnClickEventArgs e)
    {
      SortColumn = e.Column;
      SortItems();
    }

    private void listView1_SelectedIndexChanged(object sender, EventArgs e)
    {
      if (MouseButtons == MouseButtons.Right) return;

      if (listView1.SelectedIndices.Count == 0) return;

      var data = (ItemData)Items[listView1.SelectedIndices[0]].Tag!;

      ctx.SatelliteSelector.SetSelectedSatellite(data.Sat);
      ctx.PassesPanel?.ShowPasses();
      if (data.Pass != null) ctx.SatelliteSelector.SetSelectedPass(data.Pass);
    }

    private void SatelliteDetailsMNU_Click(object sender, EventArgs e)
    {
      // use the sat captured when the menu opened: a timer-driven list rebuild
      // (UpdatePassTimes -> SortItems) can clear SelectedIndices while the menu is open
      if (ContextMenuSat == null) return;
      SatelliteDetailsForm.ShowSatellite(ContextMenuSat, ctx.Presentation.Owner, ctx);
    }

    private void contextMenuStrip1_Opening(object sender, System.ComponentModel.CancelEventArgs e)
    {
      if (listView1.SelectedIndices.Count == 0) { e.Cancel = true; ContextMenuSat = null; return; }

      ContextMenuSat = ((ItemData)Items[listView1.SelectedIndices[0]].Tag!).Sat;
    }

    private void GroupViewPanel_MouseClick(object sender, MouseEventArgs e)
    {

    }

    private void listView1_MouseMove(object? sender, MouseEventArgs e)
    {
      // not HitTest(): in Details view it throws when the sub-item hit test returns -1
      // (point on the row but outside all columns)
      var item = listView1.GetItemAt(e.X, e.Y);
      if (item != null && (item.ImageIndex < 0 || !item.GetBounds(ItemBoundsPortion.Icon).Contains(e.Location))) item = null;
      if (item == AmsatToolTipItem) return;

      HideAmsatToolTip();
      if (item == null) return;

      // show after the usual hover delay
      AmsatToolTipItem = item;
      listView1.EnableItemToolTips(false);
      AmsatToolTipTimer?.Start();
    }

    private void listView1_MouseLeave(object? sender, EventArgs e)
    {
      HideAmsatToolTip();
    }

    private void AmsatToolTipTimer_Tick(object? sender, EventArgs e)
    {
      AmsatToolTipTimer?.Stop();
      if (AmsatToolTipItem?.Tag is not ItemData itemData) return;

      string text = MakeAmsatTooltip(itemData.Sat);
      if (text == "") return;

      var point = PointToClient(Cursor.Position);
      point.Offset(0, 20);
      AmsatToolTip?.Show(text, this, point);
    }

    private void HideAmsatToolTip()
    {
      AmsatToolTipTimer?.Stop();
      if (AmsatToolTipItem == null) return;

      AmsatToolTipItem = null;
      AmsatToolTip?.Hide(this);
      listView1.EnableItemToolTips(true);
    }
  }
}