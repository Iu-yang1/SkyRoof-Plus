namespace SkyRoof
{
  internal sealed partial class IcomLanSpectrumView
  {
    private IcomScopeDisplayMode displayMode;
    private IcomScope3DCamera camera3D = IcomScope3DCamera.Default;
    private MouseButtons drag3D;
    private Point start3D, last3D;
    private string scope3DReadout = "";
    private IcomScopeRenderSnapshot? reviewSnapshot;
    private IcomScope3DTuningDetails tuning3DDetails;
    internal void Set3DTuningDetails(IcomScope3DTuningDetails value)
    {
      if(tuning3DDetails==value) return;
      tuning3DDetails=value; Invalidate();
    }
    internal void SeekReview(int seconds)
    {
      var current=reviewSnapshot ?? gpuSurface?.LastPresented?.Frame ?? renderWorker.Latest;
      if(current?.Frame is not { } frame) return;
      var target=renderWorker.ReviewAt(frame.TimestampUtc.AddSeconds(seconds),renderGeneration);
      if(target==null) return;
      reviewSnapshot=target; scope3DReadout=""; Invalidate();
    }
    internal bool ReviewFrozen => reviewSnapshot != null;

    internal void SetReviewFrozen(bool value)
    {
      reviewSnapshot = value ? gpuSurface?.LastPresented?.Frame ?? renderWorker.Latest : null;
      scope3DReadout = "";
      Invalidate();
    }
    internal IcomScopeDisplayMode DisplayMode => displayMode;
    internal IcomScope3DCamera Camera3D => camera3D;
    internal event Action<IcomScope3DCamera>? Camera3DChanged;

    private IcomScopeDisplayMode EffectiveDisplayMode =>
      gpuRequested && !gpuFailed ? displayMode : IcomScopeDisplayMode.Classic;

    internal static string DisplayModeLabel(IcomScopeDisplayMode mode) => mode switch
    {
      IcomScopeDisplayMode.Surface3D => "3D",
      IcomScopeDisplayMode.Hybrid => "2D + 3D",
      IcomScopeDisplayMode.Triple => SettingsLanguage.Text("三视图", "Triple"),
      _ => "2D"
    };

    internal void SetDisplayMode(IcomScopeDisplayMode mode)
    {
      displayMode = Enum.IsDefined(mode) ? mode : IcomScopeDisplayMode.Classic;
      if (displayMode != IcomScopeDisplayMode.Classic && gpuRequested && gpuFailed)
        SetGpuWaterfall(true);
      scope3DReadout = "";
      drag3D = MouseButtons.None;
      ApplyHistoryVisibility();
      Invalidate();
    }

    internal void SetCamera3D(IcomScope3DCamera value, bool notify = false)
    {
      camera3D = value.Normalize();
      if (notify) Camera3DChanged?.Invoke(camera3D);
      Invalidate();
    }

    private void ApplyHistoryVisibility() =>
      renderWorker.Configure(model => model.SetWaterfallVisible(WaterfallVisible ||
        EffectiveDisplayMode != IcomScopeDisplayMode.Classic));

    private Rectangle Get3DRect()
    {
      if (EffectiveDisplayMode == IcomScopeDisplayMode.Classic) return Rectangle.Empty;
      GetLayout(out _, out var spectrum, out _, out var history);
      return IcomScope3DProjection.SurfaceBounds(EffectiveDisplayMode, GetSpectrumPlotRectangle(spectrum), history);
    }

    private bool Handle3DDown(MouseEventArgs e)
    {
      if (!Get3DRect().Contains(e.Location)) return false;
      if (e.Button is MouseButtons.Left or MouseButtons.Middle)
      {
        Focus();
        drag3D = e.Button;
        start3D = last3D = e.Location;
        Capture = true;
        Cursor = Cursors.Hand;
      }
      return true;
    }

    private bool Handle3DMove(MouseEventArgs e)
    {
      if (drag3D == MouseButtons.None)
      {
        if (!Get3DRect().Contains(e.Location)) return false;
        Cursor = Cursors.Hand;
        return true;
      }
      if (!Capture) return false;
      int dx = e.X - last3D.X, dy = e.Y - last3D.Y;
      last3D = e.Location;
      bool aligned=EffectiveDisplayMode is IcomScopeDisplayMode.Hybrid or IcomScopeDisplayMode.Triple;
      if (drag3D == MouseButtons.Left)
        SetCamera3D(camera3D with { Azimuth = aligned ? camera3D.Azimuth : camera3D.Azimuth + dx * 0.35f,
          Elevation = camera3D.Elevation - dy * 0.35f });
      else
      {
        var bounds = Get3DRect();
        if(aligned)
        {
          double half=0.5/HorizontalZoomFactor;
          HorizontalZoomCenter=Math.Clamp(HorizontalZoomCenter-dx/(Math.Max(1,bounds.Width)*HorizontalZoomFactor),half,1-half);
          Invalidate();
        }
        else SetCamera3D(camera3D with { Pan = camera3D.Pan + new System.Numerics.Vector2(
          2f * dx / Math.Max(1, bounds.Width), -2f * dy / Math.Max(1, bounds.Height)) });
      }
      return true;
    }

    private bool Handle3DUp(MouseEventArgs e)
    {
      if (drag3D == MouseButtons.None) return Get3DRect().Contains(e.Location);
      bool inspect = drag3D == MouseButtons.Left &&
        Math.Abs(e.X - start3D.X) + Math.Abs(e.Y - start3D.Y) < 4;
      drag3D = MouseButtons.None;
      Capture = false;
      if (inspect) Inspect3D(e.Location, tune: false);
      Camera3DChanged?.Invoke(camera3D);
      return true;
    }

    private bool Handle3DWheel(MouseEventArgs e)
    {
      if (!Get3DRect().Contains(e.Location)) return false;
      float factor = e.Delta > 0 ? 1.12f : 1 / 1.12f;
      if (ModifierKeys.HasFlag(Keys.Alt)) { SeekReview(e.Delta>0 ? 5 : -5); return true; }
      if (ModifierKeys.HasFlag(Keys.Control))
        SetZoomFactor(Math.Clamp(e.Delta > 0 ? ZoomFactor * 2 : ZoomFactor / 2, 1, 16));
      else if (ModifierKeys.HasFlag(Keys.Shift))
        SetCamera3D(camera3D with { Height = camera3D.Height * factor }, true);
      else if (EffectiveDisplayMode is IcomScopeDisplayMode.Hybrid or IcomScopeDisplayMode.Triple)
        SetZoomFactor(Math.Clamp(e.Delta > 0 ? ZoomFactor * 2 : ZoomFactor / 2, 1, 16));
      else SetCamera3D(camera3D with { Zoom = camera3D.Zoom * factor }, true);
      return true;
    }

    private bool Handle3DDoubleClick(MouseEventArgs e)
    {
      if (!Get3DRect().Contains(e.Location)) return false;
      if (e.Button == MouseButtons.Left) Inspect3D(e.Location, tune: true);
      if (e.Button == MouseButtons.Middle) SetCamera3D(IcomScope3DCamera.Default, true);
      return true;
    }

    private void Inspect3D(Point point, bool tune)
    {
      if (gpuSurface is not { } gpu || gpu.LastPresented is not { } presented ||
          presented.Viewport.Scene is not { } scene || presented.Frame.Frame is not { } frame ||
          presented.Frame.Generation != renderGeneration || !frame.Geometry.IsValid || frame.OutOfRange ||
          gpu.Width != presented.Viewport.Width || gpu.Height != presented.Viewport.Height) return;
      var snapshot = presented.Frame;
      var state = IcomScopeGpuPlotState.FromSnapshot(snapshot, scene);
      Rectangle area = scene.Surface3D;
      area.Offset(gpu.Left, gpu.Top);
      if (!IcomScope3DProjection.TryPick(snapshot.Waterfall, scene.Camera, area, point,
        (state.Start, state.End), out var hit, presented.Lag)) return;
      double fraction = state.Start + (state.End - state.Start) * hit.Fraction;
      long offset = frame.Scope == 1 ? scene.Tuning.SubOffset : scene.Tuning.MainOffset;
      long hz = checked(frame.Geometry.FrequencyAtFraction(fraction) + offset);
      var timeline=IcomScope3DHistoryTimeline.Build(snapshot.Waterfall);
      var newest=snapshot.Waterfall.Rows[snapshot.Waterfall.Head].CapturedUtc;
      string timestamp = newest?.AddSeconds(-hit.Age*timeline.Seconds).ToString("HH:mm:ss.fff") ?? "—";
      scope3DReadout = $"{FormatFrequency(hz)} · {timestamp} UTC · {hit.Level:F1}/160";
      if (tune && !HoldEnabled && !ReviewFrozen && frame.Scope == 0)
      {
        TuneFrequencyRequested?.Invoke(hz, ModifierKeys.HasFlag(Keys.Control));
        TuningCompleted?.Invoke();
      }
      Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
      base.OnKeyDown(e);
      if (EffectiveDisplayMode == IcomScopeDisplayMode.Classic) return;
      if (e.KeyCode is Keys.PageUp or Keys.PageDown)
      { SeekReview(e.KeyCode==Keys.PageUp ? -10 : 10); e.Handled=true; }
      else if (e.KeyCode == Keys.End) { SetReviewFrozen(false); e.Handled=true; }
      else if (e.KeyCode == Keys.Home)
      {
        SetCamera3D(IcomScope3DCamera.Default, true);
        e.Handled = true;
      }
      else if (e.KeyCode == Keys.F)
      {
        SetCamera3D(camera3D with { Elevation = camera3D.Elevation >= 89 ? 34 : 90 }, true);
        e.Handled = true;
      }
    }

    private void Draw3DAxisCaption(Graphics graphics, Rectangle spectrum, Color color)
    {
      var plot = GetSpectrumPlotRectangle(spectrum);
      var axis = new Rectangle(spectrum.Left, plot.Bottom, spectrum.Width, spectrum.Bottom - plot.Bottom);
      TextRenderer.DrawText(graphics, SettingsLanguage.Text(
        "频率 × 历史时间 × 相对幅度 · 前缘外 +10 秒预测 · Alt+滚轮回看", "Frequency × history × relative level · forward +10 s forecast · Alt+wheel review"),
        Font, axis, color, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
  }
}
