using System.Diagnostics;
using System.Runtime.InteropServices;
using SharpGL;
using SharpGL.Version;

namespace SkyRoof
{
  internal sealed record IcomScopeGpuViewport(int Width, int Height, IcomScopeGpuScene? Scene);
  internal sealed record IcomScopePresentedFrame(IcomScopeRenderSnapshot Frame, IcomScopeGpuViewport Viewport)
  { internal double Lag { get; init; } }

  internal sealed record IcomScopeGpuPerf(long FreshCount, double FreshFps, IcomScopePaintMetrics.Summary Timing)
  {
    internal static readonly IcomScopeGpuPerf Empty = new(0, 0, default);
    internal double PresentFps { get; init; }
    internal long InterpolatedCount { get; init; }
  }

  internal sealed class IcomScopeGpuPresenter : IDisposable
  {
    private readonly IntPtr window;
    private readonly Action<string?> status;
    private readonly object gate = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly Thread thread;
    private IcomScopeRenderSnapshot? latest;
    private IcomScopePresentedFrame? lastPresented;
    internal IcomScopePresentedFrame? LastPresented => Volatile.Read(ref lastPresented);
    private IcomScopeGpuViewport viewport = new(0, 0, null);
    private bool stopped, started;
    private int minimumGeneration;
    private long presentCount;
    private readonly IcomScopePaintMetrics metrics = new();
    private IcomScopeGpuPerf perf = IcomScopeGpuPerf.Empty;
    private long lastPerfTick, lastFreshCount, lastPresentCount, interpolatedCount;
    private long lastEpoch = -1, lastSweep;
    private double lastLag;
    internal IcomScopeGpuPerf Perf => Volatile.Read(ref perf);
    private string renderer = "starting";

    internal IcomScopeGpuPresenter(IntPtr window, Action<string?> status)
    {
      this.window = window;
      this.status = status;
      thread = new Thread(Run) { Name = "Icom Scope GPU Present", IsBackground = true };
    }

    internal long PresentCount => Interlocked.Read(ref presentCount);
    internal string Renderer => Volatile.Read(ref renderer);

    internal void Start()
    {
      lock (gate)
      {
        if (stopped || started) return;
        started = true;
        thread.Start();
      }
    }

    internal void Offer(IcomScopeRenderSnapshot value)
    {
      lock (gate)
      {
        if (stopped || value.Generation < minimumGeneration ||
            (latest != null && value.Sequence <= latest.Sequence)) return;
        latest = value;
        wake.Set();
      }
    }

    internal void Clear(int generation)
    {
      lock (gate)
      {
        if (stopped) return;
        minimumGeneration = generation;
        if (latest != null && latest.Generation < generation) latest = null;
        wake.Set();
      }
    }

    internal void SetViewport(IcomScopeGpuViewport value)
    {
      lock (gate)
      {
        if (stopped || viewport == value) return;
        viewport = value;
        wake.Set();
      }
    }

    internal void Refresh()
    {
      lock (gate)
        if (!stopped) wake.Set();
    }

    private void Run()
    {
      var gl = new OpenGL();
      IcomScopeGpuRenderer? drawing = null;
      try
      {
        if (!gl.Create(OpenGLVersion.OpenGL3_3, RenderContextType.NativeWindow, 1, 1, 32, window))
          throw new InvalidOperationException("OpenGL native context creation failed");
        gl.MakeCurrent();
        IntPtr context = WglGetCurrentContext();
        IntPtr dc = WglGetCurrentDC();
        VerifyCurrentContext(context, dc);
        // Only the back buffer is cleared/drawn; the front is retained until
        // all chart and waterfall commands are submitted.
        gl.DrawBuffer(OpenGL.GL_BACK);
        Volatile.Write(ref renderer, gl.GetString(OpenGL.GL_RENDERER) ?? "unknown renderer");
        drawing = new IcomScopeGpuRenderer(gl);
        PresentLoop(gl,drawing,context,dc);
      }
      catch (Exception ex)
      {
        Serilog.Log.Warning(ex, "Icom Scope GPU fallback");
        status(ex.Message);
      }
      finally
      {
        try
        {
          drawing?.Dispose();
          gl.MakeNothingCurrent();
          gl.RenderContextProvider?.Destroy();
        }
        catch (Exception ex)
        {
          Serilog.Log.Warning(ex, "Icom Scope GPU context teardown");
        }
        lock (gate)
        {
          stopped = true;
          wake.Dispose();
        }
      }
    }

    private void PresentLoop(OpenGL gl,IcomScopeGpuRenderer drawing,IntPtr context,IntPtr dc)
    {
      bool ready = false;
      var clock = new IcomScopeWaterfallClock();
      using var cadence = new IcomScopePresentTimer();
      bool animate = false;
      long nextDraw = 0;
      while (true)
      {
        if (!animate) wake.WaitOne();
        cadence.WaitUntil(nextDraw);
        // Coalesce only the presentation wake; the worker has already
        // processed each complete scan. Read the latest snapshot after waiting.
        wake.WaitOne(0);
        IcomScopeRenderSnapshot? frame;
        IcomScopeGpuViewport size;
        lock (gate)
        {
          if (stopped) return;
          size = viewport;
          frame = size.Scene?.ReviewFrame is { } review && review.Generation >= minimumGeneration
            ? review : latest;
        }
        animate = false;
        if (size.Width < 2 || size.Height < 2 || size.Scene == null) continue;
        long now = Stopwatch.GetTimestamp();
        long period = Stopwatch.Frequency / 60;
        nextDraw = nextDraw == 0 || now - nextDraw >= period ? now + period : nextDraw + period;
        gl.MakeCurrent();
        VerifyCurrentContext(context, dc);
        if (frame == null)
        {
          PresentBlank(gl, size, context, dc);
          continue;
        }
        long startTick = Stopwatch.GetTimestamp();
        // 3D and mixed views use the same real sweep epoch for all
        // panels; only classic 2D keeps the legacy fractional scroll.
        double lag = size.Scene.Held || size.Scene.DisplayMode!=IcomScopeDisplayMode.Classic
          ? 0 : clock.Lag(frame.Waterfall,startTick);
        animate = !size.Scene.Held && size.Scene.Waterfall.Height>1 && lag>0;
        drawing.Draw(frame, size, lag);
        SwapCurrentBuffers(context, dc);
        Volatile.Write(ref lastPresented, new IcomScopePresentedFrame(frame, size) { Lag = lag });
        Interlocked.Increment(ref presentCount);
        RecordPresent(frame, startTick, lag);
        if (ready) continue;
        ready = true;
        status(null);
      }
    }

    private void PresentBlank(OpenGL gl, IcomScopeGpuViewport size, IntPtr context, IntPtr dc)
    {
      gl.Viewport(0, 0, size.Width, size.Height);
      gl.ClearColor(0.02f, 0.03f, 0.055f, 1f);
      gl.Clear(OpenGL.GL_COLOR_BUFFER_BIT);
      SwapCurrentBuffers(context, dc);
      Volatile.Write(ref lastPresented, null);
    }

    [DllImport("opengl32.dll", EntryPoint = "wglGetCurrentContext")]
    private static extern IntPtr WglGetCurrentContext();

    [DllImport("opengl32.dll", EntryPoint = "wglGetCurrentDC")]
    private static extern IntPtr WglGetCurrentDC();

    [DllImport("gdi32.dll", EntryPoint = "SwapBuffers", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SwapBuffers(IntPtr dc);

    private static void VerifyCurrentContext(IntPtr context, IntPtr dc)
    {
      if (context == IntPtr.Zero || dc == IntPtr.Zero ||
          WglGetCurrentContext() != context || WglGetCurrentDC() != dc)
        throw new InvalidOperationException("OpenGL scope context/DC changed before presentation");
    }

    private static void SwapCurrentBuffers(IntPtr context, IntPtr dc)
    {
      VerifyCurrentContext(context, dc);
      if (!SwapBuffers(dc))
        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "OpenGL SwapBuffers failed");
    }

    private void RecordPresent(IcomScopeRenderSnapshot frame, long startTick, double lag)
    {
      var history = frame.Waterfall;
      if (history.SweepNumber > 0 && history.Epoch == lastEpoch &&
          history.SweepNumber == lastSweep && lag != lastLag) interpolatedCount++;
      lastEpoch = history.Epoch;
      lastSweep = history.SweepNumber;
      lastLag = lag;
      long now = Stopwatch.GetTimestamp();
      metrics.Record(now, now - startTick, frame.Frame?.TimestampUtc.Ticks ?? 0, DateTime.UtcNow.Ticks);
      if (lastPerfTick == 0)
      {
        lastPerfTick = now;
        lastFreshCount = metrics.FreshPaintCount;
        lastPresentCount = PresentCount;
        return;
      }
      double elapsed = (now - lastPerfTick) / (double)Stopwatch.Frequency;
      if (elapsed < 0.5) return;
      long fresh = metrics.FreshPaintCount;
      long total = PresentCount;
      Volatile.Write(ref perf, new IcomScopeGpuPerf(fresh, (fresh - lastFreshCount) / elapsed, metrics.Snapshot())
      { PresentFps = (total - lastPresentCount) / elapsed, InterpolatedCount = interpolatedCount });
      lastPresentCount = total;
      lastFreshCount = fresh;
      lastPerfTick = now;
    }

    public void Dispose()
    {
      bool join;
      lock (gate)
      {
        join = started;
        if (!stopped)
        {
          stopped = true;
          if (started) wake.Set();
          else wake.Dispose();
        }
      }
      // HWND destruction must happen after the presenting thread releases
      // its WGL context. No join is used during live drawing.
      if (join && Thread.CurrentThread != thread) thread.Join();
    }
  }
}
