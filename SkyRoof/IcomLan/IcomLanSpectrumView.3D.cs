namespace SkyRoof
{
  internal sealed partial class IcomLanSpectrumView
  {
    private IcomScopeDisplayMode displayMode;
    private IcomScope3DCamera camera3D = IcomScope3DCamera.Default;
    private MouseButtons drag3D;
    private Point start3D, last3D;
    private bool sharedPan3D;
    private IcomScope3DCamera? beforeTopDown;
    private long? hoverFrequencyHz, lockedFrequencyHz;
    private int sliceOpacity = IcomScopeFrequencySelection.DefaultOpacity;
    private readonly System.Windows.Forms.Timer hover3DTimer = new() { Interval = 100 };
    internal void SetSliceOpacity(int percent)
    {
      sliceOpacity = Math.Clamp(percent, 0, 100);
      Invalidate();
    }
    private void ClearSlice()
    {
      lockedFrequencyHz = hoverFrequencyHz = null;
      scope3DReadout = "";
      Invalidate();
    }
    private IcomScopeFrequencySelection Selection3D => new(lockedFrequencyHz ?? hoverFrequencyHz, sliceOpacity);
    private void StartHoverTimer()
    {
      if (!hover3DTimer.Enabled) hover3DTimer.Start();
    }
    private void RefreshHover3D()
    {
      hover3DTimer.Stop();
      if (lockedFrequencyHz == null && PointerInside && drag3D == MouseButtons.None && Get3DRect().Contains(PointerLocation))
        Inspect3D(PointerLocation, tune: false, hover: true);
    }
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
      hoverFrequencyHz = null;
      hover3DTimer.Stop();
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
        sharedPan3D = e.Button == MouseButtons.Middle && ModifierKeys.HasFlag(Keys.Control);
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
        if (lockedFrequencyHz == null) StartHoverTimer();
        return true;
      }
      if (!Capture) return false;
      int dx = e.X - last3D.X, dy = e.Y - last3D.Y;
      last3D = e.Location;
      if (drag3D == MouseButtons.Left)
        SetCamera3D(camera3D with { Azimuth = camera3D.Azimuth + dx * 0.35f,
          Elevation = camera3D.Elevation - dy * 0.35f });
      else
      {
        var bounds = Get3DRect();
        if(sharedPan3D)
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

    private void Inspect3D(Point point, bool tune, bool hover = false)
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
        (state.Start, state.End), out var hit, presented.Lag))
      {
        if (hover) { hoverFrequencyHz = null; scope3DReadout = ""; Invalidate(); }
        return;
      }
      long hz = IcomScopeFrequencyAxis.FromFrame(frame, scene, state).Frequency(hit.Fraction);
      if (hover) hoverFrequencyHz = hz;
      else { lockedFrequencyHz = hz; hover3DTimer.Stop(); }
      var timeline=IcomScope3DHistoryTimeline.Build(snapshot.Waterfall);
      var newest=snapshot.Waterfall.Rows[snapshot.Waterfall.Head].CapturedUtc;
      string timestamp = newest?.AddSeconds(-hit.Age*timeline.Seconds).ToString("HH:mm:ss.fff") ?? "—";
      scope3DReadout = $"{FormatFrequency(hz)} · {timestamp} UTC · {hit.Level:F1}/160 display";
      if (tune) TuneSelectedFrequency(hz, frame.Scope);
      Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
      base.OnKeyDown(e);
      if (EffectiveDisplayMode == IcomScopeDisplayMode.Classic) return;
      switch (e.KeyCode)
      {
        case Keys.Escape:
          ClearSlice();
          break;
        case Keys.PageUp:
        case Keys.PageDown:
          SeekReview(e.KeyCode == Keys.PageUp ? -10 : 10);
          break;
        case Keys.End:
          SetReviewFrozen(false);
          break;
        case Keys.Home:
          beforeTopDown = null;
          SetCamera3D(camera3D.AlignedView(), true);
          break;
        case Keys.F:
          ToggleTopDown();
          break;
        default:
          return;
      }
      e.Handled = true;
    }

    private void ToggleTopDown()
    {
      if (beforeTopDown is IcomScope3DCamera previous)
      {
        beforeTopDown = null;
        SetCamera3D(previous, true);
      }
      else
      {
        beforeTopDown = camera3D;
        SetCamera3D(camera3D.AlignedView(90), true);
      }
    }

    // 2D and waterfall hit testing uses the actual presented frame, not
    // a more recent acquisition which may have a different CENTER axis.
    private bool SelectFlatFrequency(Point point, bool locked, bool tune = false)
    {
      if (EffectiveDisplayMode == IcomScopeDisplayMode.Classic || Get3DRect().Contains(point)) return false;
      if (gpuSurface is not { } gpu || gpu.LastPresented is not { } presented ||
          presented.Viewport.Scene is not { } scene || presented.Frame.Frame is not { } frame ||
          presented.Frame.Generation != renderGeneration || !frame.Geometry.IsValid || frame.OutOfRange ||
          gpu.Width != presented.Viewport.Width || gpu.Height != presented.Viewport.Height) return false;
      var local = new Point(point.X - gpu.Left, point.Y - gpu.Top);
      Rectangle rect = scene.Plot.Contains(local) ? scene.Plot : scene.Waterfall;
      if (!rect.Contains(local) || rect.Width < 2) return false;
      var state = IcomScopeGpuPlotState.FromSnapshot(presented.Frame, scene);
      long hz = IcomScopeFrequencyAxis.FromFrame(frame, scene, state).FrequencyAtPixel(local.X, rect);
      if (locked) lockedFrequencyHz = hz;
      else if (lockedFrequencyHz == null) hoverFrequencyHz = hz;
      scope3DReadout = "";
      if (tune) TuneSelectedFrequency(hz, frame.Scope);
      Invalidate();
      return true;
    }

    private bool IsFlatSelectionArea(Point point)
    {
      if (EffectiveDisplayMode == IcomScopeDisplayMode.Classic || Get3DRect().Contains(point)) return false;
      GetLayout(out _,out var spectrum,out _,out var waterfall);
      return GetSpectrumPlotRectangle(spectrum).Contains(point) || waterfall.Contains(point);
    }

    private IcomScopeFrequencyAxis CurrentFrequencyAxis(IcomScopeFrame? frame)
    {
      GetVisibleFractionRange(HorizontalZoomFactor,HorizontalZoomCenter,out double start,out double end);
      return new(frame?.Geometry ?? default,GetDisplayFrequencyOffset(frame),start,end);
    }

    private IcomScopeFrequencyAxis PresentedFrequencyAxis(IcomScopeFrame? fallback)
    {
      if (gpuSurface?.LastPresented is { } presented && presented.Frame.Generation == renderGeneration &&
          presented.Frame.Frame is { } frame && presented.Viewport.Scene is { } scene)
      {
        var state=IcomScopeGpuPlotState.FromSnapshot(presented.Frame,scene);
        return IcomScopeFrequencyAxis.FromFrame(frame,scene,state);
      }
      return CurrentFrequencyAxis(fallback);
    }

    private void TuneSelectedFrequency(long hz, byte scope)
    {
      if (HoldEnabled || ReviewFrozen || scope != 0) return;
      TuneFrequencyRequested?.Invoke(hz, ModifierKeys.HasFlag(Keys.Control));
      TuningCompleted?.Invoke();
    }

    protected override bool IsInputKey(Keys keyData) =>
      (keyData & Keys.KeyCode) is Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown or Keys.Escape ||
      base.IsInputKey(keyData);
  }
}
