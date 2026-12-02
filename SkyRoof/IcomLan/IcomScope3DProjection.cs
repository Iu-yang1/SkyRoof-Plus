using System.Numerics;

namespace SkyRoof
{
  public enum IcomScopeDisplayMode { Classic, Surface3D, Hybrid, Triple }
  public enum IcomScopeSurfaceStyle { Solid, Wireframe, Ridges }

  internal readonly record struct IcomScope3DCamera(float Azimuth, float Elevation, float Height,
    float Zoom, Vector2 Pan, IcomScopeSurfaceStyle Style)
  {
    internal static IcomScope3DCamera Default => new(-22, 34, 0.65f, 1, Vector2.Zero, IcomScopeSurfaceStyle.Solid);
    internal IcomScope3DCamera Normalize() => this with
    {
      Azimuth = Math.Clamp(Azimuth, -80, 80), Elevation = Math.Clamp(Elevation, 10, 90),
      Height = Math.Clamp(Height, 0.2f, 1.2f), Zoom = Math.Clamp(Zoom, 0.5f, 3),
      Pan = Vector2.Clamp(Pan, -Vector2.One, Vector2.One)
    };

    internal Vector4 Rotation
    {
      get
      {
        float a = Azimuth * MathF.PI / 180, e = Elevation * MathF.PI / 180;
        return new(MathF.Cos(a), MathF.Sin(a), MathF.Cos(e), MathF.Sin(e));
      }
    }

    // The shader uses the same orthographic transform. X is frequency,
    // Y is age, and Z is relative (not calibrated dBm) scope magnitude.
    internal Vector3 Project(float frequency, float age, float level, float aspect)
    {
      var r = Rotation;
      float x = 2 * frequency - 1, y = (age - 0.5f) * 1.35f;
      float z = level / 160f * Height - 0.3f;
      float across = r.X * x - r.Y * y, away = r.Y * x + r.X * y;
      float sx = Math.Min(0.76f, 1.5f / aspect), sy = Math.Min(0.9f, 0.76f * aspect);
      return new(across * sx * Zoom + Pan.X,
        (r.Z * z + r.W * away) * sy * Zoom + Pan.Y,
        (r.Z * away - r.W * z) * 0.4f);
    }
  }

  internal readonly record struct IcomScope3DHit(float Fraction, float Age, float Level);

  internal static class IcomScope3DProjection
  {
    internal const int Columns = IcomScopeWaterfallRing.Points;
    internal static float DisplayLevel(float raw, int floor) =>
      Math.Clamp(floor <= 0 ? raw : 62 + (raw - floor) * 2.25f, 0, 160);

    // Linear interpolation is bounded by the two real bins. At integer
    // coordinates it preserves the original sample exactly; no new RF data.
    internal static bool TrySample(IcomScopeWaterfallRow row, float bin, out float level)
    {
      level = 0;
      if (row.First >= row.End) return false;
      float source = bin - (float)row.EffectiveOffset;
      if (source < row.First || source > row.End - 1) return false;
      int lo = (int)MathF.Floor(source), hi = Math.Min(lo + 1, row.End - 1);
      float f = source - lo;
      float a = DisplayLevel(row.Samples[lo], row.Floor), b = DisplayLevel(row.Samples[hi], row.Floor);
      level = a + (b - a) * f;
      return true;
    }

    internal static Rectangle SurfaceBounds(IcomScopeDisplayMode mode, Rectangle plot, Rectangle history) =>
      mode switch
      {
        IcomScopeDisplayMode.Surface3D => plot,
        IcomScopeDisplayMode.Hybrid => history,
        IcomScopeDisplayMode.Triple => new(history.X, history.Y + history.Height / 3,
          history.Width, history.Height - history.Height / 3),
        _ => Rectangle.Empty
      };

    private readonly record struct Vertex(Vector3 Position, float Level, bool Valid);
    private readonly record struct PickScene(IcomScopeWaterfallSnapshot History, IcomScope3DCamera Camera,
      IcomScope3DHistoryTimeline Timeline, (float Start, float End) Range, float Aspect);

    private static Vertex At(PickScene scene, int row, int column)
    {
      float x = column / (Columns - 1f), age = scene.Timeline.Ages[row];
      var history = scene.History;
      var source = history.Rows[(history.Head + row) % history.Rows.Length];
      bool valid = TrySample(source, (scene.Range.Start + (scene.Range.End - scene.Range.Start) * x) * (Columns - 1), out float level);
      return new(scene.Camera.Project(x, age, level, scene.Aspect), level, valid);
    }

    // Select the frontmost actual triangle, not the screen X coordinate.
    // Work is done on a user click only; the render thread has no readback.
    internal static bool TryPick(IcomScopeWaterfallSnapshot history, IcomScope3DCamera camera,
      Rectangle rect, Point point, (float Start, float End) range, out IcomScope3DHit hit)
    {
      hit = default;
      if (history.Head < 0 || history.Rows.Length < 2 || !rect.Contains(point) || rect.Width < 2 || rect.Height < 2)
        return false;
      var target = new Vector2(2f * (point.X - rect.Left) / rect.Width - 1,
        1 - 2f * (point.Y - rect.Top) / rect.Height);
      float depth = float.PositiveInfinity;
      var scene = new PickScene(history, camera, IcomScope3DHistoryTimeline.Build(history), range, rect.Width / (float)rect.Height);
      IcomScope3DHit best = default;
      var previous = new Vertex[Columns];
      var next = new Vertex[Columns];
      for (int x = 0; x < Columns; x++) previous[x] = At(scene, 0, x);
      for (int row = 0; row < history.Rows.Length - 1; row++)
      {
        for (int x = 0; x < Columns; x++) next[x] = At(scene, row + 1, x);
        if (scene.Timeline.ConnectToOlder[row])
        for (int x = 0; x < Columns - 1; x++)
        {
          Test(previous[x], previous[x+1], next[x], x, row, false);
          Test(next[x], previous[x+1], next[x+1], x, row, true);
        }
        (previous, next) = (next, previous);
      }
      hit = best;
      return float.IsFinite(depth);

      void Test(Vertex a, Vertex b, Vertex c, int x, int row, bool second)
      {
        if (!a.Valid || !b.Valid || !c.Valid) return;
        var ap = new Vector2(a.Position.X, a.Position.Y);
        var ab = new Vector2(b.Position.X, b.Position.Y) - ap;
        var ac = new Vector2(c.Position.X, c.Position.Y) - ap;
        var p = target - ap;
        float det = ab.X * ac.Y - ab.Y * ac.X;
        if (Math.Abs(det) < 1e-9f) return;
        float u = (p.X * ac.Y - p.Y * ac.X) / det;
        float v = (ab.X * p.Y - ab.Y * p.X) / det;
        if (u < 0 || v < 0 || u + v > 1) return;
        float w = 1 - u - v;
        float z = a.Position.Z * w + b.Position.Z * u + c.Position.Z * v;
        if (z >= depth || z < -1 || z > 1) return;
        depth = z;
        best = new((x + (second ? u + v : u)) / (Columns - 1f),
          (row + (second ? w + v : v)) / (history.Rows.Length - 1f),
          w * a.Level + u * b.Level + v * c.Level);
      }
    }
  }
}
