namespace SkyRoof
{
  // Dedicated native HWND. WinForms owns its placement and input routing;
  // the presenting thread owns the GL context and never touches a Control.
  internal sealed class IcomScopeGpuSurface : Control
  {
    private readonly Action<IcomScopeGpuSurface, string?> status;
    private volatile IcomScopeGpuPresenter? presenter;
    private IcomScopeRenderSnapshot? latest;
    private int minimumGeneration;
    private IcomScopeGpuScene? scene;
    private Size sceneSize;
    private Rectangle regionPlot, regionWaterfall, region3D;

    internal IcomScopeGpuSurface(Action<IcomScopeGpuSurface, string?> status)
    {
      this.status = status;
      SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
        ControlStyles.Opaque, true);
      SetStyle(ControlStyles.Selectable | ControlStyles.OptimizedDoubleBuffer, false);
      TabStop = false;
    }

    protected override CreateParams CreateParams
    {
      get
      {
        var parameters = base.CreateParams;
        parameters.ClassStyle |= 0x20; // CS_OWNDC: stable device context for WGL.
        parameters.Style |= IcomScopePaintOwnership.ClipSiblings;
        return parameters;
      }
    }

    internal Region CreateParentChromeRegion(Rectangle client) =>
      IcomScopePaintOwnership.CreateChromeRegion(client,Bounds.Location,regionPlot,regionWaterfall,region3D);

    internal long PresentCount => presenter?.PresentCount ?? 0;
    internal IcomScopePresentedFrame? LastPresented => presenter?.LastPresented;
    internal IcomScopeGpuPerf Perf => presenter?.Perf ?? IcomScopeGpuPerf.Empty;
    internal string Renderer => presenter?.Renderer ?? "starting";

    internal void Offer(IcomScopeRenderSnapshot snapshot)
    {
      if (snapshot.Generation < Volatile.Read(ref minimumGeneration)) return;
      IcomScopeRenderSnapshot? current;
      do
      {
        current = Volatile.Read(ref latest);
        if (current != null && snapshot.Sequence <= current.Sequence) return;
      }
      while (!ReferenceEquals(Interlocked.CompareExchange(ref latest, snapshot, current), current));
      presenter?.Offer(snapshot);
    }

    internal void Clear(int generation)
    {
      Volatile.Write(ref minimumGeneration, generation);
      presenter?.Clear(generation);
    }

    internal void SetScene(IcomScopeGpuScene value)
    {
      scene = value;
      sceneSize = ClientSize;
      if (regionPlot != value.Plot || regionWaterfall != value.Waterfall || region3D != value.Surface3D)
      {
        regionPlot = value.Plot;
        regionWaterfall = value.Waterfall;
        region3D = value.Surface3D;
        var region = new Region(regionPlot);
        if (!regionWaterfall.IsEmpty) region.Union(regionWaterfall);
        if (!region3D.IsEmpty) region.Union(region3D);
        var old = Region;
        Region = region;
        old?.Dispose();
      }
      UpdateViewport();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
      base.OnHandleCreated(e);
      var next = new IcomScopeGpuPresenter(Handle, error => status(this, error));
      presenter = next;
      UpdateViewport();
      next.Clear(Volatile.Read(ref minimumGeneration));
      if (Volatile.Read(ref latest) is { } snapshot) next.Offer(snapshot);
      next.Start();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
      var previous = presenter;
      presenter = null;
      previous?.Dispose();
      base.OnHandleDestroyed(e);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
      base.OnSizeChanged(e);
      UpdateViewport();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
      base.OnVisibleChanged(e);
      UpdateViewport();
    }

    // Expose windows must redraw even when there is no fresh sweep.
    protected override void OnPaint(PaintEventArgs e) => presenter?.Refresh();
    protected override void OnPaintBackground(PaintEventArgs e) { }

    private void UpdateViewport()
    {
      var size = Visible ? ClientSize : Size.Empty;
      // Bounds changes and SetScene are separate WinForms calls. Never
      // submit the previous layout with the new native window dimensions.
      presenter?.SetViewport(new(size.Width, size.Height, size == sceneSize ? scene : null));
    }

    protected override void WndProc(ref Message m)
    {
      if (m.Msg == IcomScopePaintOwnership.EraseBackground)
      {
        // No UI-thread background brush may touch the native front buffer.
        m.Result = new IntPtr(1);
        return;
      }
      if (m.Msg == 0x84) // WM_NCHITTEST; hand tuning/zoom back to the parent.
      {
        m = new Message { HWnd = m.HWnd, Msg = m.Msg, WParam = m.WParam,
          LParam = m.LParam, Result = new IntPtr(-1) }; // HTTRANSPARENT.
        return;
      }
      base.WndProc(ref m);
    }
  }
}
