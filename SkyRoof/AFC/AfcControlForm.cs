using System;
using System.Drawing;
using System.Windows.Forms;

namespace SkyRoof.AFC
{
  /// <summary>
  /// AFC operator console. Closing the visible window while RX AFC is
  /// checked hides it; the IF capture/servo stays owned by this form until
  /// the RX AFC switch is cleared or the application exits.
  /// </summary>
  public sealed partial class AfcControlForm : Form
  {
    private readonly Context ctx;
    private readonly FrequencyWidget owner;
    private readonly AfcIfInput input = new();
    private readonly AfcPolarityCalibrator polarityProbe = new();
    private readonly AfcThemePalette palette = AfcThemePalette.Current;
    private readonly PropertyGrid settingsGrid = new();
    private readonly AfcSpectrumView spectrum = new();
    private readonly TableLayoutPanel trackingLayout;
    private readonly TableLayoutPanel spectrumBlock;
    private readonly ComboBox spanBox = new();
    private readonly ComboBox averageBox = new();
    private readonly CheckBox waterfallCheck = new();
    private readonly CheckBox peakCheck = new();
    private readonly CheckBox haloCheck = new();
    private readonly CheckBox bhCheck = new();
    private DateTime displayUtc;
    private double inputRms = double.NaN, clipFraction;
    private float noiseFloorDb;
    private readonly TabControl tabs = new();
    private readonly Label heading = new();
    private readonly Label inputStatus = new();
    private readonly Label stateLabel = new();
    private readonly Label stateDetail = new();
    private readonly Label[] metrics = { new(), new(), new() };
    private readonly Label[] metricCaptions = { new(), new(), new() };
    private readonly Label[] metricHelp = { new(), new(), new() };
    private readonly Label levelCaption = new();
    private UiLanguage renderedLanguage = (UiLanguage)(-1);
    private readonly Panel[] metricCards = { new(), new(), new() };
    private readonly Button startButton = new();
    private readonly Button offButton = new();
    private readonly Button assistButton = new();
    private readonly Button autoButton = new();
    private readonly Button lockButton = new();
    private readonly Button centerButton = new();
    private readonly Label controlHint = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    private AfcSignalMode currentMode;
    private AfcLockState lastLoggedLockState = AfcLockState.Off;
    private DateTime lastLoggedAfcUtc;
    private bool active;

    internal bool CaptureRunning => active && input.IsRunning;

    public AfcControlForm(Context ctx, FrequencyWidget owner)
    {
      this.ctx = ctx;
      this.owner = owner;
      SettingsLanguage.Set(ctx.Settings.Ui.Language);
      currentMode = owner.CurrentAfcMode;
      Text = "SkyRoof - FM / CW / SSB RX AFC + TX own-echo calibration";
      Font = new Font("Segoe UI", 9.5f);
      AutoScaleMode = AutoScaleMode.Dpi;
      StartPosition = FormStartPosition.CenterParent;
      MinimumSize = new Size(720, 570);
      Size = new Size(900, 725);
      BackColor = palette.Background;
      ForeColor = palette.Text;

      BuildTabStyle();
      var trackingPage = new TabPage("RX AFC")
        { BackColor = palette.Background, ForeColor = palette.Text };
      var advancedPage = new TabPage("高级设置")
        { BackColor = palette.Background, ForeColor = palette.Text };

      var layout = trackingLayout = new TableLayoutPanel
      {
        Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
        Padding = new Padding(12, 12, 12, 12),
        BackColor = palette.Background
      };
      layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
      layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
      layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
      layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 119));
      layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 75));

      BuildHeader(layout);
      spectrumBlock = BuildSpectrumBlock(layout);

      BuildMetrics(layout);
      BuildControls(layout);
      BuildDiagnostics(layout);
      trackingPage.Controls.Add(layout);

      settingsGrid.Dock = DockStyle.Fill;
      SettingsLanguage.EnsureRegistered();
      settingsGrid.SelectedObject = ctx.Settings.Afc;
      settingsGrid.BackColor = palette.Background;
      settingsGrid.ViewBackColor = palette.Surface;
      settingsGrid.ViewForeColor = palette.Text;
      settingsGrid.HelpBackColor = palette.Surface;
      settingsGrid.HelpForeColor = palette.Text;
      settingsGrid.LineColor = palette.Border;
      settingsGrid.PropertyValueChanged += Settings_PropertyValueChanged;
      advancedPage.Controls.Add(settingsGrid);
      tabs.TabPages.Add(trackingPage);
      tabs.TabPages.Add(advancedPage);
      AddTxEchoPage();
      tabs.SelectedIndexChanged += (_, _) => MoveSharedSpectrum();
      Controls.Add(tabs);

      BindControlEvents();
      ConfigureDisplay();
      UiLocalizationService.Bind(this, RefreshLanguage);
      timer.Tick += (_, _) => RefreshDisplay();
      timer.Start();
      RefreshDisplay();
    }

    private static string T(string zh, string en) => SettingsLanguage.Text(zh, en);

    private void RefreshLanguage()
    {
      if (renderedLanguage == SettingsLanguage.Current) return;
      renderedLanguage = SettingsLanguage.Current;
      tabs.TabPages[0].Text = "RX AFC";
      tabs.TabPages[2].Text = T("高级设置", "Advanced settings");
      RefreshEchoLanguage();
      levelCaption.Text = T("AFC 控制等级", "AFC control level");
      string[] zhNames = { "多普勒预测", "残余频偏", "AFC 修正" };
      string[] enNames = { "Predicted Doppler", "Residual offset", "AFC correction" };
      string[] zhHelp = { "卫星下行预测值", "当前测量目标残差", "当前 RX 修正量" };
      string[] enHelp = { "Predicted satellite downlink", "Measured target residual", "Current RX correction" };
      for (int i = 0; i < 3; i++)
      {
        metricCaptions[i].Text = T(zhNames[i], enNames[i]);
        metricHelp[i].Text = T(zhHelp[i], enHelp[i]);
      }
      offButton.Text = T("关闭", "OFF");
      assistButton.Text = T("辅助", "ASSIST");
      autoButton.Text = T("自动", "AUTO");
      lockButton.Text = T("锁定当前", "LOCK");
      centerButton.Text = T("居中并锁定", "CENTER & LOCK");
      object? selected = settingsGrid.SelectedObject;
      settingsGrid.SelectedObject = null;
      settingsGrid.SelectedObject = selected;
      tabs.Invalidate();
    }

    private void OnSpanChanged(int hz)
    {
      int index = hz switch { 12000 => 0, 6000 => 1, 2000 => 2, _ => 3 };
      if (spanBox.SelectedIndex != index) spanBox.SelectedIndex = index;
    }

    private void ConfigureDisplay()
    {
      int ms = averageBox.SelectedIndex switch
      {
        0 => 0, 1 => 100, 3 => 400, _ => 200
      };
      input.ConfigureDisplay(bhCheck.Checked, haloCheck.Checked, ms);
    }

    private void OnDisplayFrame(AfcIfDisplayFrame frame)
    {
      // Display samples are independent from the low-rate AFC telemetry.
      // Hidden RX-AFC capture does no UI FFT and requires no repaint.
      if (!active || !Visible || !IsHandleCreated || IsDisposed) return;
      try
      {
        BeginInvoke((Action)(() =>
        {
          if (!active || IsDisposed || !Visible ||
              frame.Generation != input.Generation) return;
          displayUtc = frame.EndUtc;
          inputRms = frame.InputRms;
          clipFraction = frame.ClippingFraction;
          noiseFloorDb = frame.NoiseFloorDb;
          var snapshot = owner.AfcController.Snapshot;
          if (cwReference is { } echoReference)
           {
             spectrum.SetDisplayFrame(frame, cwCandidate?.IfOffsetHz, echoReference.ExpectedHz);
             return;
           }
           spectrum.SetDisplayFrame(frame,
            snapshot.LastObservationUtc != default &&
              snapshot.Confidence > 0 && snapshot.State == AfcLockState.Locked
              ? snapshot.ObservedIfOffsetHz : null,
            AfcSpectrumReference.DisplayMarker(ctx.Settings.Afc, currentMode));
        }));
      }
      catch (InvalidOperationException ex) when (
        IsDisposed || Disposing || !IsHandleCreated)
      {
        // Benign race: a queued IF callback arrived as the WinForms handle closed.
        Serilog.Log.Debug("Ignoring AFC UI callback after form teardown");
      }
      catch (InvalidOperationException ex)
      {
        Serilog.Log.Warning(ex, "AFC UI callback could not be marshalled");
      }
    }

    private void StyleButton(Button button)
    {
      button.Dock = DockStyle.Fill;
      button.Margin = new Padding(3);
      button.FlatStyle = FlatStyle.Flat;
      button.FlatAppearance.BorderColor = palette.Border;
      button.BackColor = palette.Surface;
      button.ForeColor = palette.Text;
      button.UseVisualStyleBackColor = false;
    }

    private AfcControlMode EffectiveControl() =>
      currentMode == AfcSignalMode.SSB && !ctx.Settings.Afc.SsbPilotEnabled && !ctx.Settings.Afc.SsbRelativeEnabled &&
        ctx.Settings.Afc.Control == AfcControlMode.Auto
        ? AfcControlMode.Assist : ctx.Settings.Afc.Control;

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
      if (CwEchoArmed) CancelCwEcho();
      if (e.CloseReason == CloseReason.UserClosing && owner.RxAfcChecked && active)
      {
        // The strip's RX AFC checkbox owns the automatic capture lifetime;
        // closing a *visible* console must not silently disable that switch.
        e.Cancel = true;
        Hide();
        return;
      }
      timer.Stop();
      if (active) Stop();
      owner.AfcTargetInvalidated -= OnTargetInvalidated;
      spectrum.TargetSelected -= OnSpectrumTargetSelected;
      spectrum.ReferenceResetRequested -= OnSpectrumReferenceResetRequested;
      input.ObservationAvailable -= OnObservation;
      input.DisplayFrameAvailable -= OnDisplayFrame;
      spectrum.SpanChanged -= OnSpanChanged;
      input.Dispose();
      timer.Dispose();
      base.OnFormClosing(e);
    }
  }
}
