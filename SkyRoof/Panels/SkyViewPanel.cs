using System.Data;
using System.Drawing.Drawing2D;
using WeifenLuo.WinFormsUI.Docking;
using VE3NEA;
using SGPdotNET.Observation;
using Serilog;

namespace SkyRoof
{
  public partial class SkyViewPanel : DockContent
  {
    private readonly Context ctx;
    private SatellitePass? Pass;
    private Dictionary<RectangleF, SatellitePass> SatLabelRects = new();
    private readonly HashSet<SatellitePass> requestedRenderTracks = new();
    private Dictionary<SatellitePass, string[]> cachedTooltips = new();
    private int labelsGeneration;
    private bool labelWorkerRunning;
    
    private Font RegularFont, BoldFont;
    private readonly List<Font> sessionFonts = new();
    private readonly Image OkImage, XMarkImage, ArrowImage, SatImage;
    private readonly Brush BlueBrush = new SolidBrush(Theme.SkyRealTimeDisk);
    private readonly Brush SilverBrush = new SolidBrush(Theme.SkyOrbitDisk);
    private readonly Brush PinkBrush = new SolidBrush(Color.FromArgb(50, 255, 0, 0));


    public SkyViewPanel() { InitializeComponent(); }

    public SkyViewPanel(Context ctx)
    {
      Log.Information("Creating SkyViewPanel");
      this.ctx = ctx;
      InitializeComponent();
      
      ctx.SkyViewPanel = this;
      ctx.Presentation.SetPanelOpen(DesktopPanel.SkyView, true);

      RegularFont = new Font(OrbitRadioBtn.Font, FontStyle.Regular);
      BoldFont = new Font(OrbitRadioBtn.Font, FontStyle.Bold);
      sessionFonts.AddRange(new[] { RegularFont, BoldFont });
      Disposed += (_, _) =>
      {
        foreach (var font in sessionFonts) font.Dispose();
      };

      // icons from https://www.iconsdb.com/
      using (var ms = new MemoryStream(Properties.Resources.ok)) { OkImage = Image.FromStream(ms); }
      using (var ms = new MemoryStream(Properties.Resources.xmark)) { XMarkImage = Image.FromStream(ms); }
      using (var ms = new MemoryStream(Properties.Resources.arrow)) { ArrowImage = Image.FromStream(ms); }
      using (var ms = new MemoryStream(Properties.Resources.satellite)) { SatImage = Image.FromStream(ms); }

      FlowPanel.BackColor = SystemColors.Window;

      // Orbit image and labels are independently refreshed at 1 Hz.
      // Buffer both surfaces so a label layout change never exposes their
      // erased intermediate background between WM_PAINT messages.
      Utils.SetDoubleBuffered(DrawPanel, true);
      Utils.SetDoubleBuffered(FlowPanel, true);
      Utils.SetDoubleBuffered(RadioButtonsPanel, true);
    }

    internal void RefreshLocalizedUi()
    {
      OrbitRadioBtn.Text = Pass == null
        ? UiLocalizationService.Get("SkyView.SelectedOrbit")
        : UiLocalizationService.Format("SkyView.OrbitNumber",
            Pass.OrbitNumber, Pass.Satellite.name);
      DrawPanel.Invalidate();
    }

    internal void UpdateDpiPresentation(float factor)
    {
      // The selected orbit label and satellite labels use dedicated fonts
      // instead of inherited WinForms fonts. Recreate at the scaled size.
      RegularFont = new Font(DrawPanel.Font, FontStyle.Regular);
      BoldFont = new Font(DrawPanel.Font, FontStyle.Bold);
      sessionFonts.AddRange(new[] { RegularFont, BoldFont });
      OrbitRadioBtn.Font = OrbitRadioBtn.Checked ? BoldFont : RegularFont;
      foreach (Label label in FlowPanel.Controls.OfType<Label>())
        label.Font = RegularFont;
      SetLabels();
      DrawPanel.Invalidate();
    }

    private void SkyViewPanel_FormClosing(object sender, FormClosingEventArgs e)
    {
      Log.Information("Closing SkyViewPanel");
      ctx.SkyViewPanel = null;
      ctx.Presentation.SetPanelOpen(DesktopPanel.SkyView, false);
    }
    
    private void radioButton_CheckedChanged(object sender, EventArgs e)
    {
      var radioBtn = (RadioButton)sender;
      if (!radioBtn.Checked) return;

      OrbitRadioBtn.Font = OrbitRadioBtn.Checked ? BoldFont : RegularFont;

      SetLabels();
      DrawPanel.Invalidate();
    }

    private void panel_Resize(object sender, EventArgs e)
    {
      DrawPanel.Invalidate();
    }




    //----------------------------------------------------------------------------------------------
    //                                  public interface
    //----------------------------------------------------------------------------------------------
    internal void SetPass(SatellitePass? pass)
    {
      if (pass == null) return;

      Pass = pass;
      OrbitRadioBtn.Text = UiLocalizationService.Format("SkyView.OrbitNumber",
        Pass.OrbitNumber, Pass.Satellite.name);
      OrbitRadioBtn.Enabled = true;

      if (ctx.SatelliteSelector.GroupSatellites.Contains(pass.Satellite) &&
        pass.StartTime < DateTime.UtcNow && pass.EndTime > DateTime.UtcNow)
        RealTimeRadioBtn.Checked = true;
      else
        OrbitRadioBtn.Checked = true;

      SetLabels();
      DrawPanel.Invalidate();
    }

    internal void ClearPass()
    {
      Pass = null;
      OrbitRadioBtn.Enabled = false;
      OrbitRadioBtn.Text = UiLocalizationService.Get("SkyView.SelectedOrbit");
      RealTimeRadioBtn.Checked = true;
      SetLabels();
      DrawPanel.Invalidate();
    }

    public void Advance() // on timer tick
    {
      var now = DateTime.UtcNow;  
      if (OrbitRadioBtn.Checked 
        && ctx.SatelliteSelector.GroupSatellites.Contains(Pass!.Satellite)
        && Pass!.StartTime < now 
        && Pass!.EndTime > now) 
          RealTimeRadioBtn.Checked = true;

      SetLabels();
      DrawPanel.Invalidate();
    }




    //----------------------------------------------------------------------------------------------
    //                                          draw
    //----------------------------------------------------------------------------------------------
    private void panel_Paint(object sender, PaintEventArgs e)
    {
      var g = e.Graphics;
      g.SmoothingMode = SmoothingMode.AntiAlias;
      DrawBackground(g);
      if (Radius <= 0) return;
      DrawRotatorPosition(g);

      SatLabelRects.Clear();

      if (OrbitRadioBtn.Checked) DrawPass(g, Pass);
      else DrawRealTime(g);
    }

    private void DrawRotatorPosition(Graphics g)
    {
      if (!ctx.RotatorControl.IsRunning()) return;
      if (ctx.RotatorControl.AntBearing == null) return; 

      // Use Az/El (radians) for coordinate calculations
      var center = AzElToXY(ctx.RotatorControl.AntBearing.Az, ctx.RotatorControl.AntBearing.El);
      float size = 4 * Math.Min(16, 0.04f * Radius + 5);

      RectangleF rect = new(center.X - size / 2, center.Y - size / 2, size, size);
      var brush = PinkBrush;
      g.FillEllipse(brush, rect);
    }

    private void DrawBackground(Graphics g)
    {
      var sizeN = g.MeasureString("N", DrawPanel.Font);
      var sizeS = g.MeasureString("S", DrawPanel.Font);
      var sizeE = g.MeasureString("E", DrawPanel.Font);
      var sizeW = g.MeasureString("W", DrawPanel.Font);

      Center = new PointF(DrawPanel.Width / 2, DrawPanel.Height / 2);
      float radiusX = Center.X - Math.Max(sizeE.Width, sizeW.Width) - 4;
      float radiusY = Center.Y - Math.Max(sizeN.Width, sizeS.Width) - 4;
      Radius = Math.Max(0, Math.Min(radiusX, radiusY));

      // fill bg
      g.FillRectangle(SystemBrushes.Window, DrawPanel.ClientRectangle);
      if (Radius <= 0) return;
      RectangleF rect = new RectangleF(Center.X - Radius, Center.Y - Radius, 2 * Radius, 2 * Radius);
      var brush = OrbitRadioBtn.Checked ? SilverBrush : BlueBrush;
      g.FillEllipse(brush, rect);

      // circles
      var pen = OrbitRadioBtn.Checked ? SystemPens.GrayText : Pens.Teal;
      for (float r = Radius / 3; r <= 1.1 * Radius; r += Radius / 3)
      {
        rect = new RectangleF(Center.X - r, Center.Y - r, 2 * r, 2 * r);
        g.DrawEllipse(pen, rect);
      }

      // straight lines
      g.DrawLine(pen, Center.X - Radius, Center.Y, Center.X + Radius, Center.Y);
      g.DrawLine(pen, Center.X, Center.Y - Radius, Center.X, Center.Y + Radius);

      // compass labels, in the grid's color
      var labelBrush = OrbitRadioBtn.Checked ? SystemBrushes.GrayText : Brushes.Teal;
      g.DrawString("N", DrawPanel.Font, labelBrush, Center.X - sizeN.Width / 2, Center.Y - Radius - sizeN.Height - 2);
      g.DrawString("S", DrawPanel.Font, labelBrush, Center.X - sizeS.Width / 2, Center.Y + Radius + 2);
      g.DrawString("E", DrawPanel.Font, labelBrush, Center.X + Radius + 2, Center.Y - sizeE.Height / 2);
      g.DrawString("W", DrawPanel.Font, labelBrush, Center.X - Radius - sizeW.Width - 2, Center.Y - sizeW.Height / 2);
    }

    private void DrawRealTime(Graphics g)
    {
      var now = DateTime.UtcNow;
      var passes = ctx.GroupPasses.Passes.Where(p => now > p.StartTime && now < p.EndTime);
      foreach (var pass in passes) DrawPass(g, pass);
    }

    private void DrawPass(Graphics g, SatellitePass? pass)
    {
      if (pass == null) return;

      var ready = pass.GetRenderTrackAsync();
      if (ready.IsFaulted || ready.IsCanceled) return;
      if (!ready.IsCompletedSuccessfully)
      {
        _ = RequestRenderTrack(pass, ready);
        return;
      }

      // Skip invalid ephemeris samples rather than throwing inside WM_PAINT.
      var track = ready.Result.Where(point => point.Observation != null).ToArray();
      if (track.Length < 2) return;

      var points = track.Select(TrackPointToXY).ToArray();
      using var pen = new Pen(Color.Green, 2f);
      g.DrawLines(pen, points);
      var startPoint = points[0];
      var endPoint = points[^1];

      float size = Math.Min(16, 0.04f * Radius + 5);
      g.TranslateTransform(startPoint.X, startPoint.Y);
      g.ScaleTransform(size / OkImage.Width, size / OkImage.Height);
      DrawImage(g, OkImage, true);
      g.ResetTransform();

      g.TranslateTransform(endPoint.X, endPoint.Y);
      g.ScaleTransform(size / XMarkImage.Width, size / XMarkImage.Height);
      DrawImage(g, XMarkImage, true);
      g.ResetTransform();

      size *= 0.8f;
      if (track.Length > 2)
        DrawArrow(g, track, track.Length / 2, size);

      var now = DateTime.UtcNow;
      if (pass.StartTime < now && pass.EndTime > now)
        DrawSat(g, pass, track, now);
    }

    private async Task RequestRenderTrack(
      SatellitePass pass, Task<List<SatellitePass.TrackPoint>> work)
    {
      if (!requestedRenderTracks.Add(pass)) return;
      try
      {
        await work;
        if (!IsDisposed && !Disposing && IsHandleCreated)
          DrawPanel.Invalidate();
      }
      catch (Exception ex)
      {
        Log.Warning(ex, "Sky View track preparation failed.");
      }
      finally { requestedRenderTracks.Remove(pass); }
    }

    // Interpolate the already prepared orbit samples. Graphics painting and
    // the real-time marker never call Orekit on the UI thread.
    private void DrawSat(Graphics g, SatellitePass pass,
      SatellitePass.TrackPoint[] track, DateTime now)
    {
      int index = Array.FindIndex(track, point => point.Utc >= now);
      if (index < 0) index = track.Length - 1;
      index = Math.Clamp(index, 1, track.Length - 1);

      var previous = track[index - 1];
      var next = track[index];
      var p1 = TrackPointToXY(previous);
      var p2 = TrackPointToXY(next);
      double seconds = (next.Utc - previous.Utc).TotalSeconds;
      double fraction = seconds > 0
        ? Math.Clamp((now - previous.Utc).TotalSeconds / seconds, 0, 1)
        : 0;
      var location = new PointF(
        p1.X + (float)((p2.X - p1.X) * fraction),
        p1.Y + (float)((p2.Y - p1.Y) * fraction));
      float angle = pass.Geostationary ? 0 :
        (float)(Math.Atan2(p2.Y - p1.Y, p2.X - p1.X) * 180 / Math.PI);
      float scale = Math.Min(1, 0.5f + 0.0013f * Radius);

      g.TranslateTransform(location.X, location.Y);
      g.RotateTransform(angle + 45);
      g.ScaleTransform(scale, scale);
      DrawImage(g, SatImage);
      g.ResetTransform();

      string text = pass.Satellite.name;
      var font = pass.Satellite == ctx.SatelliteSelector.SelectedSatellite
        ? BoldFont : RegularFont;
      var size = g.MeasureString(text, font);
      var offset = SatImage.Height / 3f * scale;
      var rect = new RectangleF(location.X + offset,
        location.Y - size.Height - offset, size.Width, size.Height);
      if (rect.Right > DrawPanel.Width) rect.X -= 2 * offset + size.Width;
      g.DrawString(text, font, SystemBrushes.WindowText, rect);
      SatLabelRects[rect] = pass;
    }

    private void DrawImage(Graphics g, Image image, bool whiteBg = false)
    {
      var size = image.Size;
      var rect = new RectangleF(-size.Width / 2, -size.Height / 2, size.Width, size.Height);
      if (whiteBg) g.FillEllipse(Brushes.White, rect); // fixed: backdrop for the transparent icon // give the transpatent symbol inside the circle a white bg
      g.DrawImage(image, rect);
    }

    private void DrawArrow(Graphics g,
      SatellitePass.TrackPoint[] track, int idx, float size)
    {
      idx = Math.Clamp(idx, 1, track.Length - 2);
      var arrowPoint = TrackPointToXY(track[idx]);
      var p1 = TrackPointToXY(track[idx - 1]);
      var p2 = TrackPointToXY(track[idx + 1]);
      float angle = (float)(Math.Atan2(p2.Y - p1.Y, p2.X - p1.X) * 180 / Math.PI);

      g.TranslateTransform(arrowPoint.X, arrowPoint.Y);
      g.RotateTransform(angle);
      g.ScaleTransform(size / ArrowImage.Width, size / ArrowImage.Height);
      DrawImage(g, ArrowImage);
      g.ResetTransform();
    }

    private PointF TrackPointToXY(SatellitePass.TrackPoint point)
    {
      return ObservationToXY(point.Observation);
    }

    private PointF ObservationToXY(TopocentricObservation obs)
    {
      return AzElToXY(obs.Azimuth.Radians, obs.Elevation.Radians);
    }

    private PointF AzElToXY(double azimuth, double elevation)
    {
      double ro = 1 - elevation / Utils.HalfPi;
      double phi = Utils.HalfPi - azimuth;

      return new PointF(
        Center.X + (float)(Radius * ro * Math.Cos(phi)),
        Center.Y - (float)(Radius * ro * Math.Sin(phi))
        );
    }

    private RectangleF GetSatRectAt(PointF point)
    {
      return SatLabelRects.Keys.FirstOrDefault(rect => rect.Contains(point));
    }




    // currently not used
    //https://stackoverflow.com/questions/3519835
    PathGradientBrush? GradientBrush;
    private PointF Center;
    private float Radius;

    private PathGradientBrush GetRadialBrush(RectangleF bounds)
    {
      if (GradientBrush != null) return GradientBrush;

      using (var ellipsePath = new GraphicsPath())
      {
        ellipsePath.AddEllipse(bounds);
        GradientBrush = new PathGradientBrush(ellipsePath);
        GradientBrush.CenterPoint = new PointF(bounds.Width / 2f, bounds.Height / 2f);
        GradientBrush.CenterColor = Color.Black; // pending: unused code path
        GradientBrush.SurroundColors = [Color.SkyBlue];
        GradientBrush.FocusScales = new PointF(0, 0);
      }
      return GradientBrush;
    }




    //----------------------------------------------------------------------------------------------
    //                                        mouse
    //----------------------------------------------------------------------------------------------
    Point MouseMovePos;

    private void DrawPanel_MouseMove(object sender, MouseEventArgs e)
    {
      if (e.Location == MouseMovePos) return;
      MouseMovePos = e.Location;

      var rect = GetSatRectAt(new PointF(e.X, e.Y));
      if (!rect.IsEmpty)
      {
        Cursor = Cursors.Hand;
        var pass = SatLabelRects[rect];

        if (!cachedTooltips.TryGetValue(pass, out var details)) return;
        string tooltip = pass.Satellite.GetTooltipText() + "\n\n" + string.Join("\n", details);
        if (tooltip != toolTip1.GetToolTip(DrawPanel))
        {
          toolTip1.ToolTipTitle = pass.Satellite.name;
          toolTip1.Show(tooltip, DrawPanel, (int)rect.Right, (int)rect.Bottom);
        }
      }
      else
      {
        Cursor = Cursors.Default;
        toolTip1.Hide(this);
      }
    }

    private void DrawPanel_MouseDown(object sender, MouseEventArgs e)
    {
      var rect = GetSatRectAt(new PointF(e.X, e.Y));
      if (!rect.IsEmpty && e.Button == MouseButtons.Left)
        {
          var sat = SatLabelRects[rect].Satellite;
        ctx.SatelliteSelector.SetSelectedSatellite(sat);
      }
    }

    private void DrawPanel_MouseLeave(object sender, EventArgs e)
    {
      toolTip1.Hide(this);
    }




    //----------------------------------------------------------------------------------------------
    //                                        labels
    //----------------------------------------------------------------------------------------------
    private sealed record LabelSnapshot(
      SatellitePass Pass, string[] Tooltip, TopocentricObservation? Observation);

    private void SetLabels()
    {
      ++labelsGeneration;
      if (!labelWorkerRunning)
        _ = RefreshLabelsAsync();
    }

    private async Task RefreshLabelsAsync()
    {
      labelWorkerRunning = true;
      try
      {
        while (!IsDisposed && !Disposing)
        {
          int generation = labelsGeneration;
          bool realTime = RealTimeRadioBtn.Checked;
          SatellitePass? selected = Pass;
          DateTime now = DateTime.UtcNow;
          var passes = realTime
            ? ctx.GroupPasses.Passes.Where(p => now > p.StartTime && now < p.EndTime).ToArray()
            : selected != null ? new[] { selected } : Array.Empty<SatellitePass>();

          var rows = await Task.Run(() => passes.Select(pass => new LabelSnapshot(
            pass, pass.GetTooltipText(), realTime ? pass.GetObservationAt(now) : null))
            .ToArray());

          if (IsDisposed || Disposing) return;
          // Discard only a different satellite/mode, not a newer one-second
          // timer tick. Otherwise heavy observations may always finish one
          // tick late and starve the labels of an updated frame.
          if (realTime != RealTimeRadioBtn.Checked ||
              !ReferenceEquals(selected, Pass)) continue;

          cachedTooltips = rows.ToDictionary(row => row.Pass, row => row.Tooltip);
          FlowPanel.SuspendLayout();
          try
          {
            if (realTime)
            {
              EnsureLabels(rows.Length * 3);
              for (int i = 0; i < rows.Length; i++)
              {
                var row = rows[i];
                bool isSelected = row.Pass.Satellite == ctx.SatelliteSelector.SelectedSatellite;
                FlowPanel.Controls[i * 3].Font = isSelected ? BoldFont : RegularFont;
                FlowPanel.Controls[i * 3].Text = row.Pass.Satellite.name;
                FlowPanel.Controls[i * 3 + 1].Text = row.Tooltip[0];
                FlowPanel.Controls[i * 3 + 2].Text = row.Observation == null
                  ? ""
                  : $"Az. {row.Observation.Azimuth.Degrees:F1}°  El. {row.Observation.Elevation.Degrees:F1}°";
              }
            }
            else if (rows.Length > 0)
            {
              var tooltip = rows[0].Tooltip;
              EnsureLabels(ORBIT_LABEL_COUNT);
              FlowPanel.Controls[0].Text = tooltip[0];
              FlowPanel.Controls[1].Text = $"{tooltip[1]}   {tooltip[2]}";
              FlowPanel.Controls[2].Text = tooltip[3];
              FlowPanel.Controls[3].Text = tooltip[4];
            }
            else
              FlowPanel.Controls.Clear();
          }
          finally { FlowPanel.ResumeLayout(); }
          // Publish completed telemetry before preparing the latest tick.
          if (generation == labelsGeneration) return;
        }
      }
      catch (Exception ex)
      {
        Log.Warning(ex, "Sky View label refresh failed.");
      }
      finally { labelWorkerRunning = false; }
    }

    private const int ORBIT_LABEL_COUNT = 4;
    private void EnsureLabels(int count)
    {
      int currentCount = FlowPanel.Controls.Count;
      if (currentCount == count) return;

      // delete if more than needed
      for (int i = currentCount - 1; i >= count; i--)
        FlowPanel.Controls.Remove(FlowPanel.Controls[i]);

      // add if less than needed
      for (int i = currentCount; i < count; i++)
        FlowPanel.Controls.Add(new Label() { AutoSize = true });

      // regular font
      foreach (Label label in FlowPanel.Controls)
        label.Font = RegularFont;

      // 3 labels per line if sat labels
      bool breaksNeeded = count != ORBIT_LABEL_COUNT;
      for (int i = 2; i < count; i += 3)
        FlowPanel.SetFlowBreak(FlowPanel.Controls[i], breaksNeeded && i % 3 == 2);
    }
  }
}
