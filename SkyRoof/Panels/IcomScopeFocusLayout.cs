namespace SkyRoof
{
  // Geometry is physical pixels; reserve history in logical pixels so DPI
  // alone cannot silently double the requested number of retained sweeps.
  internal readonly record struct IcomScopeFocusLayout(int ExpandedHeight, int CollapsedHeight,
    int ButtonWidth, int NormalRows, int ExtendedRows)
  {
    internal static IcomScopeFocusLayout Calculate(int toolbarRowHeight, int dpi, int historyRows)
    {
      double scale = Math.Max(96, dpi) / 96.0;
      int expanded = Math.Max((int)Math.Ceiling(36 * scale), toolbarRowHeight) * 2 + 4;
      // The action lives in the existing scope header, not a separate row.
      const int collapsed = 0;
      int normal = Math.Clamp(historyRows, 40, 800);
      int extra = (int)Math.Ceiling((expanded - collapsed) / scale);
      return new(expanded, collapsed, (int)Math.Ceiling(30 * scale),
        normal, Math.Min(800, normal + extra));
    }
  }
}
