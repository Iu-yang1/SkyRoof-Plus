namespace SkyRoof
{
  internal readonly record struct IcomScopeFrequencySelection(long? FrequencyHz, int OpacityPercent)
  {
    internal const int DefaultOpacity = 12;
    internal float Alpha => Math.Clamp(OpacityPercent, 0, 100) / 100f;
  }

  internal readonly record struct IcomScopeFrequencyAxis(IcomScopeGeometry Geometry, long Offset,
    double Start, double End)
  {
    internal float Fraction(long hz)
    {
      if (!Geometry.IsValid || End <= Start) return -1;
      double u = (Geometry.FractionForFrequency(hz - Offset) - Start) / (End - Start);
      return u >= -1e-7 && u <= 1 + 1e-7 ? (float)Math.Clamp(u, 0, 1) : -1;
    }

    internal long Frequency(float fraction) =>
      checked(Geometry.FrequencyAtFraction(Start + (End - Start) * Math.Clamp(fraction, 0, 1)) + Offset);

    internal long FrequencyAtPixel(int x, Rectangle rect) =>
      Frequency((x - rect.Left) / (float)Math.Max(1, rect.Width - 1));

    internal static IcomScopeFrequencyAxis FromFrame(IcomScopeFrame frame,
      IcomScopeGpuScene scene, IcomScopeGpuPlotState state) =>
      new(frame.Geometry, frame.Scope == 1 ? scene.Tuning.SubOffset : scene.Tuning.MainOffset,
        state.Start, state.End);
  }
}
