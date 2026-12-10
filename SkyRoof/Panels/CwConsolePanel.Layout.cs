namespace SkyRoof
{
  public sealed partial class CwConsolePanel
  {
    private TableLayoutPanel? skimmerRoot;
    private Action<float>? scaleWorkspace;

    internal void ApplyWorkspaceScale(float factor)
    {
      if (skimmerRoot is not { } root) return;
      scaleWorkspace ??= CaptureWorkspaceScale(root);
      scaleWorkspace(factor);
    }

    internal static Action<float> CaptureWorkspaceScale(TableLayoutPanel root)
    {
      // The shared dock scaler adjusts fonts, margins and control bounds,
      // but does not adjust absolute TableLayoutPanel row/column styles.
      var tables = new List<TableLayoutPanel> { root };
      if (root.GetControlFromPosition(0, 3) is { } workspace)
        CollectTables(workspace, tables);
      var rows = tables.SelectMany(table => table.RowStyles.Cast<RowStyle>())
        .Where(row => row.SizeType == SizeType.Absolute)
        .Select(row => (Style: row, Baseline: row.Height)).ToArray();
      var columns = tables.SelectMany(table => table.ColumnStyles.Cast<ColumnStyle>())
        .Where(column => column.SizeType == SizeType.Absolute)
        .Select(column => (Style: column, Baseline: column.Width)).ToArray();
      return factor =>
      {
        foreach (var table in tables) table.SuspendLayout();
        try
        {
          foreach (var row in rows) row.Style.Height = MathF.Round(row.Baseline * factor);
          foreach (var column in columns) column.Style.Width = MathF.Round(column.Baseline * factor);
        }
        finally
        {
          foreach (var table in tables.AsEnumerable().Reverse()) table.ResumeLayout(false);
          root.Parent?.PerformLayout();
          foreach (var table in tables) table.PerformLayout();
        }
      };
    }

    private static void CollectTables(Control control, List<TableLayoutPanel> tables)
    {
      if (control is TableLayoutPanel table) tables.Add(table);
      foreach (Control child in control.Controls) CollectTables(child, tables);
    }
  }
}
