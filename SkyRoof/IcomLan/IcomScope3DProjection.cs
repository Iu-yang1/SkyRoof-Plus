using System.Numerics;

namespace SkyRoof
{
  public enum IcomScopeDisplayMode { Classic, Surface3D, Hybrid, Triple }
  public enum IcomScopeSurfaceStyle { Solid, Wireframe, Ridges }

  internal readonly record struct IcomScope3DCamera(float Azimuth, float Elevation, float Height,
    float Zoom, Vector2 Pan, IcomScopeSurfaceStyle Style)
  {
    internal IcomScope3DCamera AlignedView(float elevation = 34) =>
      this with { Azimuth = 0, Elevation = elevation, Zoom = 1, Pan = Vector2.Zero };
    internal (float X, float Y) Scale(float aspect)
    {
      var r = Rotation;
      float horizontalExtent = Math.Abs(r.X) + 0.675f * Math.Abs(r.Y);
      float awayExtent = Math.Abs(r.Y) + 0.675f * Math.Abs(r.X);
      float verticalExtent = 2 * Math.Abs(r.W) * awayExtent + Math.Abs(r.Z) * (Height + 0.004f);
      // Fit the fixed RF volume, not the instantaneous signal peaks: the
      // history stays stable between sweeps and weak signals do not pump.
      float sy = Math.Min(1.76f / Math.Max(0.01f, verticalExtent), Math.Max(0.9f, 0.76f * aspect));
      return (1 / Math.Max(1, horizontalExtent), sy);
    }
    internal float VerticalOrigin(float aspect)
    {
      var (_,sy) = Scale(aspect);
      return (0.06f - Rotation.Z * (Height / 2 - 0.302f) * sy) * Zoom;
    }

    internal static IcomScope3DCamera Default => new(0, 34, 0.65f, 1, Vector2.Zero, IcomScopeSurfaceStyle.Solid);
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
      var (sx, sy) = Scale(aspect);
      return new(across * sx * Zoom + Pan.X,
        (r.Z * z + r.W * away) * sy * Zoom + Pan.Y + VerticalOrigin(aspect),
        (r.Z * away - r.W * z) * 0.4f);
    }
  }

  internal readonly record struct IcomScope3DHit(float Fraction, float Age, float Level);

  internal static class IcomScope3DProjection
  {
    internal const int Columns = IcomScopeWaterfallRing.Points;
    // Display height only: compress noise-floor ripples, then expand
    // above-knee signals using remaining raw headroom. No RF recalibration.
    internal static float DisplayLevel(float raw, int floor)
    {
      if(floor<=0) return Math.Clamp(raw,0,160);
      float headroom=Math.Max(1,160-floor);
      float knee=Math.Min(6,headroom*0.25f);
      float delta=raw-floor;
      const float baseline=24;
      if(delta<=knee) return Math.Clamp(baseline+delta*0.35f,0,160);
      float atKnee=baseline+knee*0.35f;
      float relative=Math.Clamp((delta-knee)/(headroom-knee),0,1);
      return atKnee+(160-atKnee)*MathF.Pow(relative,0.7f);
    }

    // Uniform-grid shape-preserving Hermite. Zero slope at extrema and
    // clipped boundaries; harmonic mean otherwise. No synthetic RF peaks.
    internal static float Interpolate(float before,float a,float b,float after,float t)
    {
      static float Slope(float left,float right) =>
        left*right>0 ? 2*left*right/(left+right) : 0;
      float delta=b-a, m0=Slope(a-before,delta), m1=Slope(delta,after-b);
      float t2=t*t,t3=t2*t;
      return Math.Clamp(a+(3*t2-2*t3)*delta+(t3-2*t2+t)*m0+(t3-t2)*m1,
        Math.Min(a,b),Math.Max(a,b));
    }

    internal static bool TrySample(IcomScopeWaterfallRow row, float bin, out float level)
    {
      level = 0;
      if (row.First >= row.End) return false;
      float source = bin - (float)row.EffectiveOffset;
      if (source < row.First || source > row.End - 1) return false;
      int lo = (int)MathF.Floor(source), hi = Math.Min(lo + 1, row.End - 1);
      float Value(int i) => DisplayLevel(row.Samples[Math.Clamp(i,row.First,row.End-1)],row.Floor);
      level=Interpolate(Value(lo-1),Value(lo),Value(hi),Value(hi+1),source-lo);
      return true;
    }

    internal static int TripleWaterfallHeight(int historyHeight) => historyHeight * 2 / 5;

    internal static Rectangle SurfaceBounds(IcomScopeDisplayMode mode, Rectangle plot, Rectangle history) =>
      mode switch
      {
        IcomScopeDisplayMode.Surface3D => plot,
        IcomScopeDisplayMode.Hybrid => history,
        IcomScopeDisplayMode.Triple => new(history.X, history.Y + TripleWaterfallHeight(history.Height),
          history.Width, history.Height - TripleWaterfallHeight(history.Height)),
        _ => Rectangle.Empty
      };

    private readonly record struct Vertex(Vector3 Position, float Level, bool Valid);
    private readonly record struct PickScene(IcomScopeWaterfallSnapshot History, IcomScope3DCamera Camera,
      IcomScope3DMesh Mesh, (float Start, float End) Range, float Aspect);

    private static Vertex At(PickScene scene, int row, int column)
    {
      float x = column / (scene.Mesh.Columns - 1f), age = scene.Mesh.RenderAge(row);
      bool valid = scene.Mesh.TrySample(scene.History,row,column,scene.Range,out float level);
      return new(scene.Camera.Project(x, age, level, scene.Aspect), level, valid);
    }

    // Orthographic ray bounds: solve the inverse projection at the two
    // extremal heights. All possible surface hits lie between them.
    private static (Vector2 Min, Vector2 Max) RayBounds(IcomScope3DCamera camera, Vector2 point, float aspect)
    {
      var r = camera.Rotation;
      var (sx,sy) = camera.Scale(aspect);
      float across = (point.X-camera.Pan.X)/(sx*camera.Zoom);
      float screenY = (point.Y-camera.Pan.Y-camera.VerticalOrigin(aspect))/(sy*camera.Zoom);
      Vector2 AtHeight(float z)
      {
        float away = (screenY-r.Z*z)/r.W;
        float x = r.X*across+r.Y*away;
        float y = -r.Y*across+r.X*away;
        return new((x+1)/2, y/1.35f+0.5f);
      }
      var a=AtHeight(-0.3f);
      var b=AtHeight(camera.Height-0.3f);
      return (Vector2.Min(a,b),Vector2.Max(a,b));
    }

    private static Rectangle CandidateCells(PickScene scene, Vector2 point)
    {
      var (min,max)=RayBounds(scene.Camera,point,scene.Aspect);
      var mesh=scene.Mesh;
      if(max.X<0 || min.X>1 || max.Y<0 || min.Y>1) return Rectangle.Empty;
      int left=Math.Max(0,(int)MathF.Floor(min.X*(mesh.Columns-1))-1);
      int right=Math.Min(mesh.Columns-1,(int)MathF.Ceiling(max.X*(mesh.Columns-1))+1);
      int first=0,last=mesh.Groups.Length-1;
      while(first<last && mesh.RenderAge(first+1)<min.Y-0.00001f) first++;
      while(last>first && mesh.RenderAge(last-1)>max.Y+0.00001f) last--;
      return Rectangle.FromLTRB(left,first,right,last);
    }

    // Select the frontmost actual triangle, not the screen X coordinate.
    internal static bool TryPick(IcomScopeWaterfallSnapshot history, IcomScope3DCamera camera,
      Rectangle rect, Point point, (float Start, float End) range, out IcomScope3DHit hit, double lag = 0)
    {
      hit = default;
      if (history.Head < 0 || history.Rows.Length < 2 || !rect.Contains(point) || rect.Width < 2 || rect.Height < 2)
        return false;
      var target = new Vector2(2f * (point.X - rect.Left + 0.5f) / rect.Width - 1,
        1 - 2f * (point.Y - rect.Top + 0.5f) / rect.Height);
      float depth = float.PositiveInfinity;
      var mesh = IcomScope3DMesh.Build(history, rect, range, lag);
      if (mesh.Groups.Length < 2) return false;
      var scene = new PickScene(history, camera, mesh, range, rect.Width / (float)rect.Height);
      IcomScope3DHit best = default;
      int columns = mesh.Columns;
      var candidates=CandidateCells(scene,target);
      if(candidates.Width<=0 || candidates.Height<=0) return false;
      var previous = new Vertex[columns];
      var next = new Vertex[columns];
      for (int x = candidates.Left; x <= candidates.Right; x++) previous[x] = At(scene, candidates.Top, x);
      for (int row = candidates.Top; row < candidates.Bottom; row++)
      {
        for (int x = candidates.Left; x <= candidates.Right; x++) next[x] = At(scene, row + 1, x);
        if (mesh.Groups[row].ConnectToOlder)
        for (int x = candidates.Left; x < candidates.Right; x++)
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
        float t=second ? w+v : v;
        float age=mesh.Groups[row].Age+(mesh.Groups[row+1].Age-mesh.Groups[row].Age)*t;
        float renderAge=mesh.RenderAge(row)+(mesh.RenderAge(row+1)-mesh.RenderAge(row))*t;
        if (renderAge > 1) return;
        depth = z;
        best = new((x + (second ? u + v : u)) / (columns - 1f), age,
          w * a.Level + u * b.Level + v * c.Level);
      }
    }
  }
}
