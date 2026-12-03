namespace SkyRoof
{
  // Grow-only storage, independent of logical view size. GPU storage stays
  // owned by the rendering thread and is released with the WGL context.
  internal static class IcomScopeGpuCapacity
  {
    private const int Block = 128;

    internal static int GrowAxis(int current, int required)
    {
      if (required <= current) return current;
      return checked((required + Block - 1) / Block * Block);
    }

    internal static Size Grow(Size current, Size required) =>
      new(GrowAxis(current.Width, required.Width), GrowAxis(current.Height, required.Height));
  }
}
