using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof
{
  public sealed partial class IcomLanSpectrumPanel : DockContent
  {
    private readonly Context ctx;

    private static readonly long[] ScopeSpanValues =
    [
      2_500,
      5_000,
      10_000,
      25_000,
      50_000,
      100_000,
      250_000,
      500_000
    ];

    private readonly ComboBox ScopeBandBox = new();
    private readonly ComboBox ScopeModeBox = new();
    private readonly ComboBox SpanEdgeBox = new();
    private readonly Button FixedEdgeEditBtn = new();
    private readonly NumericUpDown ReferenceBox = new();
    private readonly ComboBox SweepSpeedBox = new();
    private readonly ComboBox VbwBox = new();
    private readonly Label GeometryLabel = new();
    private readonly Button StartStopBtn = new();
    private readonly Button ClearBtn = new();
    private readonly Button HoldBtn = new();
    private readonly Button PeakBtn = new();
    private readonly Button WaterfallBtn = new();
    private readonly Button ReadbackBtn = new();
    private readonly ComboBox AverageBox = new();
    private readonly ComboBox SmoothBox = new();
    private readonly ComboBox ZoomBox = new();
    private readonly ComboBox DisplayModeBox = new();
    private readonly Button SettingsBtn = new();
    private readonly Label StatusLabel = new();
    private readonly Label StatsLabel = new();
    private readonly Button DiagnosticsBtn = new();
    private readonly ToolTip ScopeTips = new() { AutoPopDelay = 18000, InitialDelay = 350 };
    private readonly FlowLayoutPanel RadioToolbar = new();
    private readonly FlowLayoutPanel DisplayToolbar = new();
    private readonly FlowLayoutPanel ScopeActionsToolbar = new();
    private readonly Button MoreScopeControlsBtn = new();

    private readonly Dictionary<string, FlowLayoutPanel> ScopeGroups = new();
    private readonly Dictionary<string, Control[]> ScopeGroupMembers = new();
    private TableLayoutPanel? SpectrumRootLayout;
    private TableLayoutPanel? SpectrumToolbarLayout;
    private ScopeToolbarDensity ScopeLayoutDensity = ScopeToolbarDensity.Standard;
    private bool UpdatingScopeLayout;
    private int ScopeToolbarRowHeight;
    private readonly Button ScopeFoldButton = new();
    private readonly IcomLanSpectrumView SpectrumView = new();
    private readonly System.Windows.Forms.Timer UiTimer = new() { Interval = 500 };
    private readonly IcomScopeFrameRouter FrameRouter = new();
    private IcomScopeState ScopeState => FrameRouter.State;
    private readonly IcomScopeController ScopeController;
    private readonly IcomScopeUiFrameMailbox ScopeFrameMailbox = new(1);
    private int ScopeCaptureEpoch;
    private Action<IcomScopeFrame>? primaryFrameHandler, nativeFrameHandler;
    private byte LastGeometryUiScope = byte.MaxValue;
    private byte LastGeometryUiMode = byte.MaxValue;
    private long LastGeometryUiA = -1;
    private long LastGeometryUiB = -1;
    private readonly IcomScopePendingControls PendingScopeControls = new();
    private long UnconfirmedScopeControlCount;

    private IcomLanSpectrumCapture? Capture;
    private IcomLanSpectrumCapture? NativeLanAssistCapture;
    private readonly object meterStateSync = new();
    private IcomMeterSnapshot meterState = new();
    private DateTime NextCatMeterPollUtc = DateTime.MinValue;
    private int CatMeterPollIndex;
    private long LastCatMeterReadbackTicks;
    internal IcomDirectLanTxAudioStatus TxAudioStatus =>
      Capture?.TxAudioStatus ?? ctx.DirectLanMediaOwner?.TxAudioStatus ??
        new IcomDirectLanTxAudioStatus(
          false, ctx.Settings.IcomDirectLan.Transmit.Enabled, 0, -120, 0);
    internal bool HasRecentExternalMeterReadback =>
      DateTime.UtcNow.Ticks - Interlocked.Read(ref LastCatMeterReadbackTicks) <
      TimeSpan.FromSeconds(3).Ticks;
    internal IcomMeterSnapshot MeterSnapshot
    {
      get
      {
        if (Capture == null && ctx.DirectLanMediaOwner?.IsActive == true)
          return ctx.DirectLanMediaOwner.MeterSnapshot;
        lock (meterStateSync) return meterState;
      }
    }
    private long LastScopeFrames;
    private long LastScopeUpdates;
    private DateTime LastRateTime = DateTime.UtcNow;
    private double ScopeFps;
    private double WaveformUpdateFps;
    private double FreshPaintFps;
    private long LastFreshPaintCount;
    private double WaterfallDeliveryFps;
    private long LastProcessedSweeps;
    private bool LastStatsUsedNativeLan;
    private bool LocalHold;
    private bool PeakHold;
    private bool UpdatingScopeControlUi;
    private bool SpanEdgeShowsSpan = true;
    private int PendingEdgeSyncScope = -1;
    private bool ScopeReadbackCompletedForSession;
    private bool ScopeReadbackRequestedForSession;
    private DateTime LastScopeReadbackRequestUtc = DateTime.MinValue;
    private int ScopeReadbackAttempts;
    private const int MaxInitialScopeReadbackAttempts = 3;
    // The incremental handshake reads 16 individual CI-V registers across CAT
    // cycles, never monopolizing the PTT/Doppler command lock.
    private static readonly TimeSpan ScopeReadbackRetryDelay = TimeSpan.FromSeconds(35);
    private bool PendingControlSettingsApply;
    private string LastDiagnosticsText = "Spectrum diagnostics are not available while capture is stopped.";
    private DateTime LastFixedEdgeConfirmationRequestUtc = DateTime.MinValue;
    private IcomScopeReadbackState? LastScopeReadback;
    private DateTime? LastScopeReadbackUtc;
    private CatControlEngine? LastScopeControlBackend;
    private IcomSkyCatScopeClient? SkyCatScopeControl;
    private bool LastIndependentSkyCatReady;

    public IcomLanSpectrumPanel(Context ctx)
    {
      this.ctx = ctx;
      ScopeController =
        new IcomScopeController(
          () => ctx.CatControl.GetIcomScopeControlBackend() != null
            ? ctx.CatControl.RequestIcomScopeOutput()
            : SkyCatScopeControl?.RequestScopeOutput() == true,
          request =>
            ctx.CatControl.GetIcomScopeControlBackend() != null
              ? ctx.CatControl.RequestIcomScopeControl(request)
              : SkyCatScopeControl?.RequestControl(request) == true,
          directLanControlRequest: request =>
            Capture?.RequestDirectScopeControl(request) == true);

      ctx.CatControl.IcomScopeReadbackReceived +=
        CatControl_IcomScopeReadbackReceived;
      ctx.CatControl.IcomFixedEdgeReadbackReceived +=
        CatControl_IcomFixedEdgeReadbackReceived;
      ctx.CatControl.IcomMeterReadbackReceived +=
        CatControl_IcomMeterReadbackReceived;

      Text = "Icom LAN Spectrum";
      Name = "IcomLanSpectrumPanel";
      ClientSize = new Size(940, 620);
      MinimumSize = new Size(560, 360);

      ctx.IcomLanSpectrumPanel = this;
      ctx.Presentation.SetPanelOpen(DesktopPanel.IcomLanSpectrum, true);

      BuildUi();
      LoadSettingsToUi();

      Shown += (_, _) =>
      {
        IcomLanSpectrumSettings settings =
          ctx.Settings.IcomLanSpectrum;

        if (settings.AutoStart &&
            settings.Source != IcomLanSpectrumSource.DirectLan)
        {
          StartCapture();
        }
        else if (settings.Source == IcomLanSpectrumSource.DirectLan)
        {
          StatusLabel.Text =
            "Direct LAN is experimental and never auto-starts. Close RS-BA1/other remote clients, then click Start manually.";
        }
      };

      FormClosing += IcomLanSpectrumPanel_FormClosing;

      UiTimer.Tick += (_, _) =>
      {
        RefreshTuningOverlay();
        RefreshScopeGeometryUi();
        RefreshUiStatus();
        PollIcomMetersViaCatIfDue();
      };
      UiTimer.Start();
    }

    private const float ScopeOperatorFontPt = 10.0f;

    private static int ScopeTextWidth(string text, Font font) =>
      TextRenderer.MeasureText(text, font, Size.Empty,
        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;

    private static int ScopeGroupWidth(FlowLayoutPanel group) =>
      group.Width + group.Margin.Horizontal;

    private int MeasureScopeComboWidth(ComboBox combo)
    {
      int text = combo.Items.Cast<object>()
        .Select(item => ScopeTextWidth(item.ToString() ?? "", combo.Font))
        .DefaultIfEmpty(0).Max();
      // Native ComboBox button size is OS/DPI-dependent, not a fixed 28px.
      int chrome = SystemInformation.VerticalScrollBarWidth +
        (int)Math.Ceiling(12d * DeviceDpi / 96);
      return Math.Max(52, text + chrome);
    }

    private void RefreshScopeDynamicWidths()
    {
      // SPAN / EDGE contents are populated after the initial UI build.
      // Measure again AFTER changing items, as well as after a DPI change.
      foreach (Control item in ScopeGroupMembers.Values.SelectMany(x => x))
      {
        if (item is ComboBox combo)
          item.Width = MeasureScopeComboWidth(combo);
        else if (item is NumericUpDown)
          item.Width = Math.Max(72, ScopeTextWidth("-20.0", item.Font) +
            SystemInformation.VerticalScrollBarWidth + 10);
        else if (item is Label label)
          item.Width = IcomScopeToolbarLayout.CaptionWidth(
            label.Text, label.Font, DeviceDpi);
        else if (item is Button button)
          item.Width = Math.Max(38, ScopeTextWidth(button.Text, item.Font) + 17);
      }
      foreach (Control item in ScopeGroupMembers.Values.SelectMany(x => x))
        item.Height = item is ComboBox ? item.PreferredSize.Height :
          Math.Max(item.Font.Height + 9, 27);
    }

    private FlowLayoutPanel AddScopeGroup(
      string name, FlowLayoutPanel destination, params Control[] controls)
    {
      var group = new FlowLayoutPanel
      {
        Name = "Scope_" + name,
        WrapContents = false, AutoScroll = false, AutoSize = false,
        FlowDirection = FlowDirection.LeftToRight,
        Margin = new Padding(0, 0, 3, 0),
        Padding = Padding.Empty, BackColor = ScopeUiColors.Current.Surface
      };
      foreach (Control item in controls)
        group.Controls.Add(item); // Preserve the original event handlers.
      ScopeGroups.Add(name, group);
      ScopeGroupMembers.Add(name, controls);
      destination.Controls.Add(group);
      return group;
    }

    private void InitializeToolbarLayout()
    {
      ScopeUiColors colors = ScopeUiColors.Current;
      var radio = RadioToolbar.Controls.Cast<Control>().ToArray();
      var display = DisplayToolbar.Controls.Cast<Control>().ToArray();

      // Font scaling is performed only by WinForms / Windows DPI.
      // A smaller dock must never rewrite a control's Font.Size.
      foreach (Control item in radio.Concat(display))
      {
        item.Font = new Font(SystemFonts.MessageBoxFont.FontFamily,
          ScopeOperatorFontPt, item.Font.Style);
        if (item is Label label)
        {
          label.AutoSize = false;
          label.TextAlign = ContentAlignment.MiddleLeft;
          item.Width = IcomScopeToolbarLayout.CaptionWidth(
            label.Text, label.Font, DeviceDpi);
        }
        else if (item is ComboBox combo)
          item.Width = MeasureScopeComboWidth(combo);
        else if (item is NumericUpDown)
          item.Width = Math.Max(72, ScopeTextWidth("-20.0", item.Font) + 29);
        else if (item is Button button)
        {
          button.AutoSize = false;
          item.Width = Math.Max(38, ScopeTextWidth(button.Text, item.Font) + 17);
        }

        item.Height = item is ComboBox ? item.PreferredSize.Height
          : Math.Max(item.Font.Height + 9, 27);
        item.Margin = new Padding(0, 2, item is Label ? 2 : 3, 2);
        if (item is ComboBox or NumericUpDown or Button)
        {
          item.BackColor = colors.Surface;
          item.ForeColor = colors.Text;
        }
        else if (item is Label)
          item.ForeColor = colors.Muted;
      }

      Label R(string text) => radio.OfType<Label>().Single(c => c.Text == text);
      Label D(string text) => display.OfType<Label>().Single(c => c.Text == text);

      AddScopeGroup("r-band", RadioToolbar, ScopeBandBox);
      AddScopeGroup("r-mode", RadioToolbar, ScopeModeBox);
      AddScopeGroup("r-span", RadioToolbar, SpanEdgeBox, FixedEdgeEditBtn);
      AddScopeGroup("r-ref", RadioToolbar, R("REF"), ReferenceBox);
      AddScopeGroup("r-speed", RadioToolbar, SweepSpeedBox);
      AddScopeGroup("r-vbw", RadioToolbar, R("VBW:"), VbwBox);

      AddScopeGroup("d-start", DisplayToolbar, StartStopBtn);
      AddScopeGroup("d-clear", DisplayToolbar, ClearBtn);
      AddScopeGroup("d-hold", DisplayToolbar, HoldBtn);
      AddScopeGroup("d-peak", DisplayToolbar, PeakBtn);
      AddScopeGroup("d-wf", DisplayToolbar, WaterfallBtn);
      AddScopeGroup("d-avg", DisplayToolbar, D("AVG"), AverageBox);
      AddScopeGroup("d-smooth", DisplayToolbar, D("SMOOTH"), SmoothBox);
      AddScopeGroup("d-zoom", DisplayToolbar, D("ZOOM"), ZoomBox);
      AddScopeGroup("d-view", DisplayToolbar, DisplayModeBox);

      // The frequency geometry is already shown in SpectrumView's heading.
      // Retain its data source and make it available from the SPAN tooltip.
      RadioToolbar.Controls.Remove(GeometryLabel);
      GeometryLabel.Visible = false;
      ScopeTips.SetToolTip(SpanEdgeBox, GeometryLabel.Text);

      ScopeActionsToolbar.Controls.Add(SettingsBtn);
      ScopeActionsToolbar.Controls.Add(ReadbackBtn);
      MoreScopeControlsBtn.Text = "MORE";
      MoreScopeControlsBtn.Font = new Font(SystemFonts.MessageBoxFont.FontFamily,
        ScopeOperatorFontPt);
      MoreScopeControlsBtn.AutoSize = false;
      MoreScopeControlsBtn.Width =
        ScopeTextWidth(MoreScopeControlsBtn.Text, MoreScopeControlsBtn.Font) + 18;
      MoreScopeControlsBtn.Height = Math.Max(27, MoreScopeControlsBtn.Font.Height + 9);
      MoreScopeControlsBtn.Margin = new Padding(0, 2, 3, 2);
      MoreScopeControlsBtn.Click += (_, _) => ShowMoreScopeControlsDialog();
      ScopeTips.SetToolTip(MoreScopeControlsBtn,
        "Additional scope controls, including those omitted in the compact layout.");
      ScopeActionsToolbar.Controls.Add(MoreScopeControlsBtn);

      // Readback / Settings stay pinned to the right edge of the second row.
      ScopeActionsToolbar.FlowDirection = FlowDirection.RightToLeft;
      ScopeActionsToolbar.WrapContents = false;
      ScopeActionsToolbar.AutoScroll = false;
      ScopeActionsToolbar.Dock = DockStyle.Fill;
      ScopeActionsToolbar.Margin = Padding.Empty;
      ScopeActionsToolbar.Padding = new Padding(1, 0, 1, 0);
      ScopeActionsToolbar.BackColor = colors.Surface;
      ScopeActionsToolbar.ForeColor = colors.Text;
      SpectrumToolbarLayout!.Controls.Add(ScopeActionsToolbar, 1, 1);
      SpectrumToolbarLayout.ColumnStyles[1].Width = 1;

      RefreshScopeDynamicWidths();
      UpdateScopeGroupMeasurements();
      ApplyThemeToToolbar();
      FitToolbarsToWidth();
    }

    private void UpdateScopeGroupMeasurements()
    {
      // All widths are actual current-device pixels, including Win32 native
      // ComboBoxes. Never measure with a hard-coded 96 DPI font assumption.
      ScopeToolbarRowHeight = Math.Max(
        (int)Math.Ceiling(36d * DeviceDpi / 96),
        ScopeGroupMembers.Values.SelectMany(c => c).Concat(
          new Control[] { MoreScopeControlsBtn })
          .Max(c => c.Height) + 10);
      // Center each native Win32 control vertically without feeding previous
      // margins into a future row-height calculation (avoids resize drift).
      foreach (Control item in ScopeGroupMembers.Values.SelectMany(c => c)
        .Concat(new Control[] { ReadbackBtn, SettingsBtn, MoreScopeControlsBtn }))
      {
        Padding old = item.Margin;
        item.Margin = new Padding(old.Left,
          Math.Max(1, (ScopeToolbarRowHeight -
            RadioToolbar.Padding.Vertical - item.Height) / 2),
          old.Right, 0);
      }
      foreach (var (name, group) in ScopeGroups)
      {
        int width = 0;
        foreach (Control item in ScopeGroupMembers[name])
        {
          if (item == FixedEdgeEditBtn && SpanEdgeShowsSpan)
            continue;
          width += item.Width + item.Margin.Horizontal;
        }
        group.Width = Math.Max(1, width + group.Padding.Horizontal);
        group.Height = Math.Max(1,
          ScopeToolbarRowHeight - RadioToolbar.Padding.Vertical);
      }
      if (SpectrumRootLayout != null && SpectrumToolbarLayout != null)
      {
        SpectrumToolbarLayout.RowStyles[0].Height = ScopeToolbarRowHeight;
        SpectrumToolbarLayout.RowStyles[1].Height = ScopeToolbarRowHeight;
        ApplyScopeFocusLayout();
      }
    }

    private void InitializeScopeFoldButton(ScopeUiColors colors)
    {
      ScopeFoldButton.Name = "ScopeFoldButton";
      ScopeFoldButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
      ScopeFoldButton.TabStop = true;
      ScopeFoldButton.Margin = Padding.Empty;
      ScopeFoldButton.FlatStyle = FlatStyle.Flat;
      ScopeFoldButton.FlatAppearance.BorderColor = colors.Border;
      ScopeFoldButton.BackColor = Color.FromArgb(5, 8, 14);
      ScopeFoldButton.ForeColor = Color.Gainsboro;
      ScopeFoldButton.Click += (_, _) =>
      {
        var settings = ctx.Settings.IcomLanSpectrum;
        settings.ToolbarCollapsed = !settings.ToolbarCollapsed;
        ApplyScopeFocusLayout();
        if (!settings.ToolbarCollapsed) FitToolbarsToWidth();
        ctx.Settings.SaveToFile();
      };
      SpectrumView.Controls.Add(ScopeFoldButton);
      SpectrumView.Resize += (_, _) => PositionScopeFoldButton();
      SpectrumView.FontChanged += (_, _) => PositionScopeFoldButton();
      PositionScopeFoldButton();
    }

    private void PositionScopeFoldButton()
    {
      int width = (int)Math.Ceiling(30d * DeviceDpi / 96);
      int height = Math.Max(24, SpectrumView.Font.Height + 8);
      ScopeFoldButton.SetBounds(Math.Max(0, SpectrumView.ClientSize.Width - width), 0, width, height);
      ScopeFoldButton.BringToFront();
      SpectrumView.SetHeaderActionWidth(width);
    }

    private void ApplyScopeFocusLayout()
    {
      if (SpectrumRootLayout is not { } root || SpectrumToolbarLayout is not { } toolbar) return;
      var settings = ctx.Settings.IcomLanSpectrum;
      var layout = IcomScopeFocusLayout.Calculate(ScopeToolbarRowHeight, DeviceDpi, settings.WaterfallRows);
      root.SuspendLayout();
      try
      {
        toolbar.Visible = !settings.ToolbarCollapsed;
        root.RowStyles[0].Height = settings.ToolbarCollapsed ? layout.CollapsedHeight : layout.ExpandedHeight;
        PositionScopeFoldButton();
        ScopeFoldButton.Text = settings.ToolbarCollapsed ? "▼" : "▲";
        string label = settings.ToolbarCollapsed
          ? SettingsLanguage.Text("展开频谱控件", "Expand spectrum controls")
          : SettingsLanguage.Text("折叠频谱控件", "Collapse spectrum controls");
        ScopeFoldButton.AccessibleName = label;
        ScopeTips.SetToolTip(ScopeFoldButton, label);
        SpectrumView.SetFocusHistory(layout, settings.ToolbarCollapsed);
      }
      finally { root.ResumeLayout(true); }
    }

    private void ApplyThemeToToolbar()
    {
      ScopeUiColors colors = ScopeUiColors.Current;
      foreach (FlowLayoutPanel bar in new[]
        { RadioToolbar, DisplayToolbar, ScopeActionsToolbar })
        bar.BackColor = colors.Surface;
      foreach (FlowLayoutPanel group in ScopeGroups.Values)
        group.BackColor = colors.Surface;

      foreach (Control item in ScopeGroupMembers.Values.SelectMany(c => c)
        .Concat(new Control[] { ReadbackBtn, SettingsBtn, MoreScopeControlsBtn }))
      {
        if (item is Label) item.ForeColor = colors.Muted;
        else if (item is Button button && button != HoldBtn &&
          button != PeakBtn && button != WaterfallBtn)
        {
          button.UseVisualStyleBackColor = false;
          button.BackColor = colors.Surface;
          button.ForeColor = colors.Text;
        }
      }
      UpdateDisplayButtons();
    }

    private int GroupBudget(params string[] names) =>
      names.Sum(name => ScopeGroupWidth(ScopeGroups[name]));

    private void FitToolbarsToWidth()
    {
      if (UpdatingScopeLayout || ctx.Settings.IcomLanSpectrum.ToolbarCollapsed || SpectrumRootLayout == null ||
        SpectrumToolbarLayout == null || ScopeGroups.Count == 0 ||
        RadioToolbar.ClientSize.Width <= 0)
        return;

      UpdatingScopeLayout = true;
      SpectrumToolbarLayout.SuspendLayout();
      RadioToolbar.SuspendLayout();
      DisplayToolbar.SuspendLayout();
      ScopeActionsToolbar.SuspendLayout();
      try
      {
        UpdateScopeGroupMeasurements();
        int available = Math.Min(
          RadioToolbar.ClientSize.Width, SpectrumToolbarLayout.ClientSize.Width) - 6;

        const string R = "r-band,r-mode,r-span,r-ref,r-speed,r-vbw";
        const string D = "d-start,d-clear,d-hold,d-peak,d-wf,d-avg,d-smooth,d-zoom,d-view";
        string[] standardRadio = R.Split(',');
        string[] standardDisplay = D.Split(',');
        string[] compactRadio = "r-band,r-mode,r-span,r-ref".Split(',');
        string[] compactDisplay = "d-start,d-clear,d-hold,d-peak,d-wf,d-view".Split(',');
        string[] restrictedRadio = "r-band,r-mode,r-span".Split(',');
        string[] restrictedDisplay = "d-start,d-hold,d-view".Split(',');
        string[] minimalRadio = "r-mode,r-span".Split(',');
        string[] minimalDisplay = "d-start,d-view".Split(',');

        int actionStandard = ReadbackBtn.Width + ReadbackBtn.Margin.Horizontal +
          SettingsBtn.Width + SettingsBtn.Margin.Horizontal + 4;
        int actionMore = actionStandard + MoreScopeControlsBtn.Width +
          MoreScopeControlsBtn.Margin.Horizontal;
        int actionMinimal = SettingsBtn.Width + SettingsBtn.Margin.Horizontal +
          MoreScopeControlsBtn.Width + MoreScopeControlsBtn.Margin.Horizontal + 4;
        int groupPadding = RadioToolbar.Padding.Horizontal + 6;
        int displayPadding = DisplayToolbar.Padding.Horizontal + 6;

        var plan = IcomScopeToolbarLayout.Pick(
          available,
          GroupBudget(standardRadio) + groupPadding,
          GroupBudget(standardDisplay) + displayPadding + actionMore,
          GroupBudget(compactRadio) + groupPadding,
          GroupBudget(compactDisplay) + displayPadding + actionMore,
          GroupBudget(restrictedRadio) + groupPadding,
          GroupBudget(restrictedDisplay) + displayPadding + actionMore,
          GroupBudget(minimalRadio) + groupPadding,
          GroupBudget(minimalDisplay) + displayPadding + actionMinimal);

        ScopeLayoutDensity = plan;
        string[] radioKeep = plan switch
        {
          ScopeToolbarDensity.Standard => standardRadio,
          ScopeToolbarDensity.Compact => compactRadio,
          ScopeToolbarDensity.Restricted => restrictedRadio,
          _ => minimalRadio
        };
        string[] displayKeep = plan switch
        {
          ScopeToolbarDensity.Standard => standardDisplay,
          ScopeToolbarDensity.Compact => compactDisplay,
          ScopeToolbarDensity.Restricted => restrictedDisplay,
          _ => minimalDisplay
        };
        var rVisible = radioKeep.ToHashSet(StringComparer.Ordinal);
        var dVisible = displayKeep.ToHashSet(StringComparer.Ordinal);
        foreach (var (name, group) in ScopeGroups)
          group.Visible = name.StartsWith("r-", StringComparison.Ordinal)
            ? rVisible.Contains(name) : dVisible.Contains(name);

        MoreScopeControlsBtn.Visible = true;
        ReadbackBtn.Visible = plan != ScopeToolbarDensity.Minimal;
        SpectrumToolbarLayout.ColumnStyles[1].Width =
          plan == ScopeToolbarDensity.Minimal ? actionMinimal : actionMore;
        // Do not leave previous panel widths when changing DockPanel tabs.
        // Explicit right-side reservation is recomputed on each resize.
        ScopeActionsToolbar.PerformLayout();
      }
      finally
      {
        ScopeActionsToolbar.ResumeLayout(true);
        DisplayToolbar.ResumeLayout(true);
        RadioToolbar.ResumeLayout(true);
        SpectrumToolbarLayout.ResumeLayout(true);
        UpdatingScopeLayout = false;
      }
    }

    private string ScopeToolbarDiagnostics()
    {
      var lines = new List<string>
      {
        $"Toolbar layout: {ScopeLayoutDensity}; collapsed={ctx.Settings.IcomLanSpectrum.ToolbarCollapsed}",
        $"Toolbar DPI: {DeviceDpi}; MainForm DPI: {ctx.Presentation.Owner.DeviceDpi}",
        $"Toolbar font: {ScopeOperatorFontPt:0.0} pt (never width-scaled)",
        $"Dock client: {ClientSize.Width} × {ClientSize.Height} px",
        $"Toolbar rows: {RadioToolbar.ClientSize.Width} / {DisplayToolbar.ClientSize.Width} × {ScopeToolbarRowHeight} px",
        $"Right action reserve: {SpectrumToolbarLayout?.ColumnStyles[1].Width:0} px",
        $"Spectrum content: {SpectrumView.ClientSize.Width} × {SpectrumView.ClientSize.Height} px"
      };
      foreach (var (key, group) in ScopeGroups)
      {
        if (!group.Visible) continue;
        var bar = group.Parent;
        int right = group.Right + group.Margin.Right;
        bool outOfBounds = bar != null &&
          right > bar.ClientSize.Width - bar.Padding.Right;
        lines.Add($"  {key}: x={group.Left}, w={group.Width}, right={right}, " +
          $"container={bar?.ClientSize.Width}, clipped={outOfBounds}");
      }
      foreach (Control item in ScopeActionsToolbar.Controls)
      {
        if (!item.Visible) continue;
        lines.Add($"  action {item.Text}: x={item.Left}, w={item.Width}, " +
          $"clipped={!IcomScopeToolbarLayout.IsWithin(
            item.Left, item.Width, ScopeActionsToolbar.ClientSize.Width)}");
      }
      lines.Add($"Toolbar mode: {(SpanEdgeShowsSpan ? "SPAN" : "EDGE")}");
      return string.Join(Environment.NewLine, lines);
    }

    private void BuildUi()
    {
      var colors = ScopeUiColors.Current;
      var root = new TableLayoutPanel
      {
        Dock = DockStyle.Fill,
        ColumnCount = 1,
        RowCount = 4,
        Padding = new Padding(8),
        BackColor = colors.Background,
        ForeColor = colors.Text
      };
      root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      root.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
      root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
      root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
      root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));

      // Two DPI-aware rows with separately reserved right-hand actions.
      var toolbar = new TableLayoutPanel
      {
        Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2,
        Margin = new Padding(0, 0, 0, 2), Padding = Padding.Empty,
        BackColor = colors.Background
      };
      SpectrumRootLayout = root;
      SpectrumToolbarLayout = toolbar;
      toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 1));
      toolbar.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
      toolbar.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
      foreach (var bar in new[] { RadioToolbar, DisplayToolbar })
      {
        bar.Dock = DockStyle.Fill;
        bar.WrapContents = false;
        bar.AutoScroll = false;
        bar.AutoSize = false;
        bar.FlowDirection = FlowDirection.LeftToRight;
        bar.Padding = new Padding(2, 1, 2, 1);
        bar.Margin = Padding.Empty;
        bar.BackColor = colors.Surface;
        bar.ForeColor = colors.Text;
      }
      toolbar.Controls.Add(RadioToolbar, 0, 0);
      toolbar.SetColumnSpan(RadioToolbar, 2);
      toolbar.Controls.Add(DisplayToolbar, 0, 1);
      RadioToolbar.Resize += (_, _) => FitToolbarsToWidth();
      DisplayToolbar.Resize += (_, _) => FitToolbarsToWidth();

      ScopeBandBox.DropDownStyle = ComboBoxStyle.DropDownList;
      ScopeBandBox.Width = 84;
      ScopeBandBox.Items.AddRange(new object[] { "AUTO", "MAIN", "SUB" });
      ScopeBandBox.Margin = new Padding(0, 3, 8, 3);
      ScopeBandBox.SelectedIndexChanged +=
        (_, _) =>
        {
          IcomLanScopeBand selected =
            (IcomLanScopeBand)Math.Clamp(
              ScopeBandBox.SelectedIndex,
              0,
              2);
          FrameRouter.Select(selected, ClearScopeDisplay, SpectrumView.PushFrame);
          RefreshScopeGeometryUi();

          if (!UpdatingScopeControlUi)
          {
            SaveUiSettings();

            if (selected !=
                  IcomLanScopeBand.Auto &&
                CanSendScopeControl())
            {
              byte scope =
                selected ==
                  IcomLanScopeBand.Sub
                  ? (byte)1
                  : (byte)0;

              if (SendScopeControl(
                    IcomScopeControlRequest
                      .ForSelectedScope(
                        scope),
                    $"selected {(scope == 1 ? "SUB" : "MAIN")} scope"))
                PendingEdgeSyncScope =
                  scope;
            }
          }

          RefreshScopeGeometryUi();
          UpdateScopeControlAvailability();
        };
      RadioToolbar.Controls.Add(ScopeBandBox);

      ScopeModeBox.DropDownStyle =
        ComboBoxStyle.DropDownList;
      ScopeModeBox.Width = 92;
      ScopeModeBox.Items.AddRange(IsIc705Scope ? new object[] { "CENTER", "FIXED" } :
        new object[]
        {
          "CENTER",
          "FIXED",
          "SCROLL-C",
          "SCROLL-F"
        });
      ScopeModeBox.Margin =
        new Padding(0, 3, 6, 3);
      ScopeModeBox.SelectionChangeCommitted +=
        (_, _) =>
        {
          if (UpdatingScopeControlUi ||
              ScopeModeBox.SelectedIndex < 0)
            return;

          IcomScopeMode mode =
            (IcomScopeMode)
            ScopeModeBox.SelectedIndex;

          ConfigureSpanEdgeControl(
            mode is IcomScopeMode.Center or
              IcomScopeMode.ScrollCenter,
            operatorInitiated: true);
          UpdateScopeControlAvailability();

          if (!TryGetControlScope(
                out byte scope))
            return;

          bool routed =
            SendScopeControl(
              IcomScopeControlRequest.ForMode(
                scope,
                mode),
              $"mode {ScopeModeBox.SelectedItem}");

          if (routed &&
              mode is
                IcomScopeMode.Fixed or
                IcomScopeMode.ScrollFixed)
          {
            int edge =
              Math.Clamp(
                ctx.Settings.IcomLanSpectrum
                  .ScopeEdgeNumber,
                1,
                (IsIc705Scope ? 3 : 4));

            SendScopeControl(
              IcomScopeControlRequest.ForEdge(
                scope,
                edge),
              $"edge {edge}");
          }
        };
      RadioToolbar.Controls.Add(ScopeModeBox);

      SpanEdgeBox.DropDownStyle =
        ComboBoxStyle.DropDownList;
      SpanEdgeBox.Width = 86;
      SpanEdgeBox.Margin =
        new Padding(0, 3, 6, 3);
      SpanEdgeBox.SelectionChangeCommitted +=
        (_, _) =>
        {
          if (UpdatingScopeControlUi ||
              SpanEdgeBox.SelectedIndex < 0 ||
              !TryGetControlScope(
                out byte scope))
            return;

          IcomLanSpectrumSettings settings =
            ctx.Settings.IcomLanSpectrum;

          if (SpanEdgeShowsSpan)
          {
            long span =
              ScopeSpanValues[
                SpanEdgeBox.SelectedIndex];

            SendScopeControl(
              IcomScopeControlRequest.ForSpan(
                scope,
                span),
              $"span {FormatHalfSpan(span)}");
          }
          else
          {
            int edge =
              SpanEdgeBox.SelectedIndex + 1;

            settings.ScopeEdgeNumber =
              edge;
            ctx.Settings.SaveToFile();

            SendScopeControl(
              IcomScopeControlRequest.ForEdge(
                scope,
                edge),
              $"edge {edge}");
          }
        };
      RadioToolbar.Controls.Add(SpanEdgeBox);

      FixedEdgeEditBtn.Text = "EDGE…";
      FixedEdgeEditBtn.AutoSize = true;
      FixedEdgeEditBtn.Visible = false;
      FixedEdgeEditBtn.Margin =
        new Padding(0, 2, 6, 2);
      FixedEdgeEditBtn.Click +=
        (_, _) => EditSelectedFixedEdge();

      var fixedEdgeMenu =
        new ContextMenuStrip();
      fixedEdgeMenu.Items.Add(
        "Read selected Edge preset from IC-9700",
        null,
        (_, _) => RequestSelectedFixedEdgeReadback());
      FixedEdgeEditBtn.ContextMenuStrip =
        fixedEdgeMenu;

      RadioToolbar.Controls.Add(
        FixedEdgeEditBtn);

      RadioToolbar.Controls.Add(
        new Label
        {
          AutoSize = true,
          Text = "REF",
          Margin =
            new Padding(0, 7, 3, 0)
        });

      ReferenceBox.Minimum = -20;
      ReferenceBox.Maximum = 20;
      ReferenceBox.DecimalPlaces = 1;
      ReferenceBox.Increment = 0.5m;
      ReferenceBox.Width = 62;
      ReferenceBox.Margin =
        new Padding(0, 3, 6, 3);
      ReferenceBox.ValueChanged +=
        (_, _) =>
        {
          if (UpdatingScopeControlUi ||
              !ReferenceBox.Focused)
            return;

          double referenceDb =
            (double)ReferenceBox.Value;

          ctx.Settings.IcomLanSpectrum
            .ScopeReferenceLevelDb =
            referenceDb;
          ctx.Settings.SaveToFile();

          SendScopeControlToBothReceivers(
            scope =>
              IcomScopeControlRequest
                .ForReferenceLevel(
                  scope,
                  referenceDb),
            $"reference {referenceDb:+0.0;-0.0;0.0} dB");
        };
      RadioToolbar.Controls.Add(ReferenceBox);

      SweepSpeedBox.DropDownStyle =
        ComboBoxStyle.DropDownList;
      SweepSpeedBox.Width = 70;
      SweepSpeedBox.Items.AddRange(
        new object[]
        {
          "FAST",
          "MID",
          "SLOW"
        });
      SweepSpeedBox.Margin =
        new Padding(0, 3, 8, 3);
      SweepSpeedBox.SelectionChangeCommitted +=
        (_, _) =>
        {
          if (UpdatingScopeControlUi ||
              SweepSpeedBox.SelectedIndex < 0)
            return;

          IcomScopeSweepSpeed speed =
            (IcomScopeSweepSpeed)
            SweepSpeedBox.SelectedIndex;

          ctx.Settings.IcomLanSpectrum
            .ScopeSweepSpeed =
            speed;
          ctx.Settings.SaveToFile();

          SendScopeControlToBothReceivers(
            scope =>
              IcomScopeControlRequest
                .ForSweepSpeed(
                  scope,
                  speed),
            $"speed {SweepSpeedBox.SelectedItem}");
        };
      RadioToolbar.Controls.Add(SweepSpeedBox);

      RadioToolbar.Controls.Add(
        new Label
        {
          AutoSize = true,
          Text = "VBW:",
          Margin = new Padding(0, 7, 3, 0)
        });

      VbwBox.DropDownStyle =
        ComboBoxStyle.DropDownList;
      VbwBox.Width = 72;
      VbwBox.Items.AddRange(
        new object[]
        {
          "NARROW",
          "WIDE"
        });
      VbwBox.Margin =
        new Padding(0, 3, 8, 3);
      VbwBox.SelectionChangeCommitted +=
        (_, _) =>
        {
          if (UpdatingScopeControlUi ||
              VbwBox.SelectedIndex < 0)
            return;

          IcomScopeVbw vbw =
            (IcomScopeVbw)VbwBox.SelectedIndex;

          ctx.Settings.IcomLanSpectrum
            .ScopeVbw =
            vbw;
          ctx.Settings.IcomLanSpectrum
            .ManageAdvancedScopeControls =
            true;
          ctx.Settings.SaveToFile();

          SendScopeControlToBothReceivers(
            scope =>
              IcomScopeControlRequest
                .ForVbw(
                  scope,
                  vbw),
            $"VBW {VbwBox.SelectedItem}");
        };
      RadioToolbar.Controls.Add(VbwBox);

      GeometryLabel.AutoSize = false;
      GeometryLabel.Width = 114;
      GeometryLabel.Height = 28;
      GeometryLabel.AutoEllipsis = true;
      GeometryLabel.TextAlign = ContentAlignment.MiddleLeft;
      GeometryLabel.Text = UiLocalizationService.Get("Spectrum.Waiting");
      GeometryLabel.ForeColor = SystemColors.GrayText;
      GeometryLabel.Margin = new Padding(0, 7, 12, 0);
      RadioToolbar.Controls.Add(GeometryLabel);

      StartStopBtn.Text = "START";
      StartStopBtn.AutoSize = true;
      StartStopBtn.Margin = new Padding(0, 2, 6, 2);
      StartStopBtn.Click += (_, _) =>
      {
        if (Capture == null)
          StartCapture();
        else
          StopCapture();
      };
      DisplayToolbar.Controls.Add(StartStopBtn);

      ClearBtn.Text = "CLEAR";
      ClearBtn.AutoSize = true;
      ClearBtn.Margin = new Padding(0, 2, 6, 2);
      ClearBtn.Click += (_, _) =>
      {
        FrameRouter.Clear(ClearScopeDisplay);
        RefreshScopeGeometryUi();
      };
      DisplayToolbar.Controls.Add(ClearBtn);

      HoldBtn.Text = "HOLD";
      HoldBtn.AutoSize = true;
      HoldBtn.Margin = new Padding(0, 2, 6, 2);
      HoldBtn.Click += (_, _) =>
      {
        LocalHold = !LocalHold;
        FrameRouter.SetHold(LocalHold);
        SpectrumView.SetHold(LocalHold);
        UpdateDisplayButtons();
        UpdateScopeControlAvailability();

        if (!LocalHold)
        {
          RequestScopeOutputIfDue(
            force: true);

          if (PendingControlSettingsApply)
          {
            PendingControlSettingsApply =
              false;
            ApplyControlSettings();
          }
          else
          {
            RequestInitialScopeReadbackIfNeeded();
          }
        }
      };
      DisplayToolbar.Controls.Add(HoldBtn);

      PeakBtn.Text = "PEAK";
      PeakBtn.AutoSize = true;
      PeakBtn.Margin = new Padding(0, 2, 6, 2);
      PeakBtn.Click += (_, _) =>
      {
        PeakHold = !PeakHold;
        SpectrumView.SetPeakHold(PeakHold);
        UpdateDisplayButtons();
      };

      var peakMenu = new ContextMenuStrip();
      peakMenu.Items.Add(
        "Clear peak hold",
        null,
        (_, _) => SpectrumView.ClearPeakHold());
      PeakBtn.ContextMenuStrip = peakMenu;
      DisplayToolbar.Controls.Add(PeakBtn);

      WaterfallBtn.Text = "WF";
      WaterfallBtn.AutoSize = true;
      WaterfallBtn.Margin = new Padding(0, 2, 6, 2);
      WaterfallBtn.Click += (_, _) =>
      {
        IcomLanSpectrumSettings settings =
          ctx.Settings.IcomLanSpectrum;
        settings.ShowWaterfall =
          !settings.ShowWaterfall;
        SpectrumView.SetWaterfallVisible(
          settings.ShowWaterfall);
        ctx.Settings.SaveToFile();
        UpdateDisplayButtons();
      };
      DisplayToolbar.Controls.Add(WaterfallBtn);

      DisplayToolbar.Controls.Add(
        new Label
        {
          AutoSize = true,
          Text = "AVG",
          Margin = new Padding(2, 7, 3, 0)
        });

      AverageBox.DropDownStyle =
        ComboBoxStyle.DropDownList;
      AverageBox.Width = 58;
      AverageBox.Items.AddRange(
        new object[]
        {
          "OFF",
          "2",
          "4",
          "8"
        });
      AverageBox.Margin =
        new Padding(0, 3, 6, 3);
      AverageBox.SelectedIndexChanged +=
        (_, _) =>
        {
          if (UpdatingScopeControlUi ||
              AverageBox.SelectedIndex < 0)
            return;

          int sweeps =
            AverageBox.SelectedIndex switch
            {
              0 => 1,
              1 => 2,
              2 => 4,
              _ => 8
            };

          ctx.Settings.IcomLanSpectrum
            .SpectrumAverageSweeps =
            sweeps;
          SpectrumView.SetAverageSweeps(
            sweeps);
          ctx.Settings.SaveToFile();
        };
      DisplayToolbar.Controls.Add(AverageBox);

      DisplayToolbar.Controls.Add(
        new Label
        {
          AutoSize = true,
          Text = "SMOOTH",
          Margin = new Padding(2, 7, 3, 0)
        });

      SmoothBox.DropDownStyle =
        ComboBoxStyle.DropDownList;
      SmoothBox.Width = 58;
      SmoothBox.Items.AddRange(
        new object[]
        {
          "OFF",
          "3",
          "5",
          "9"
        });
      SmoothBox.Margin =
        new Padding(0, 3, 6, 3);
      SmoothBox.SelectedIndexChanged +=
        (_, _) =>
        {
          if (UpdatingScopeControlUi ||
              SmoothBox.SelectedIndex < 0)
            return;

          int bins =
            SmoothBox.SelectedIndex switch
            {
              0 => 1,
              1 => 3,
              2 => 5,
              _ => 9
            };

          ctx.Settings.IcomLanSpectrum
            .SpectrumSmoothingBins =
            bins;
          SpectrumView.SetSmoothingBins(
            bins);
          ctx.Settings.SaveToFile();
        };
      DisplayToolbar.Controls.Add(SmoothBox);

      DisplayToolbar.Controls.Add(
        new Label
        {
          AutoSize = true,
          Text = "ZOOM",
          Margin = new Padding(2, 7, 3, 0)
        });

      ZoomBox.DropDownStyle =
        ComboBoxStyle.DropDownList;
      ZoomBox.Width = 58;
      ZoomBox.Items.AddRange(
        new object[]
        {
          "1×",
          "2×",
          "4×",
          "8×",
          "16×"
        });
      ZoomBox.Margin =
        new Padding(0, 3, 6, 3);
      ZoomBox.SelectedIndexChanged +=
        (_, _) =>
        {
          if (UpdatingScopeControlUi ||
              ZoomBox.SelectedIndex < 0)
            return;

          int factor =
            1 << ZoomBox.SelectedIndex;

          SpectrumView.SetZoomFactor(
            factor);
        };
      DisplayToolbar.Controls.Add(ZoomBox);
      DisplayModeBox.DropDownStyle = ComboBoxStyle.DropDownList;
      IcomScope3DMenu.RefreshModes(DisplayModeBox, ctx.Settings.IcomLanSpectrum.DisplayMode);
      DisplayModeBox.SelectedIndexChanged += (_, _) =>
      {
        if (UpdatingScopeControlUi || DisplayModeBox.SelectedIndex < 0) return;
        var settings = ctx.Settings.IcomLanSpectrum;
        settings.DisplayMode = (IcomScopeDisplayMode)DisplayModeBox.SelectedIndex;
        if (settings.DisplayMode != IcomScopeDisplayMode.Classic)
        {
          settings.UseGpuWaterfall = true;
          SpectrumView.SetGpuWaterfall(true);
        }
        SpectrumView.SetDisplayMode(settings.DisplayMode);
        ctx.Settings.SaveToFile();
      };
      SpectrumView.Camera3DChanged += camera =>
      {
        ctx.Settings.IcomLanSpectrum.StoreCamera(camera);
        ctx.Settings.SaveToFile();
      };
      DisplayToolbar.Controls.Add(DisplayModeBox);

      ReadbackBtn.Text = "SYNC";
      ReadbackBtn.AutoSize = true;
      ReadbackBtn.Margin =
        new Padding(0, 2, 6, 2);
      ReadbackBtn.Click +=
        (_, _) => { RefreshHardwareFilter(); RequestScopeReadback(restart: true); };
      DisplayToolbar.Controls.Add(
        ReadbackBtn);

      SettingsBtn.Text = "SETS";
      SettingsBtn.AutoSize = true;
      SettingsBtn.Margin = new Padding(0, 2, 0, 2);
      SettingsBtn.Click += (_, _) => ShowScopeSettings(ScopeDialogOwner);

      ScopeTips.SetToolTip(ScopeBandBox, "选择自动/主接收机/副接收机。只读来源仍可本地切换。");
      ScopeTips.SetToolTip(ScopeModeBox, "电台频谱模式：CENTER / FIXED / SCROLL。需要可写 CAT 控制通道。");
      ScopeTips.SetToolTip(SpanEdgeBox, "设置频谱跨度或固定边界预设；依当前模式自动切换。");
      ScopeTips.SetToolTip(ReferenceBox, "向 IC-9700 写入频谱 REF 参考等级，须等待真实读回确认。");
      ScopeTips.SetToolTip(SweepSpeedBox, "电台扫描速度；此项可能修改无线电设备状态。");
      ScopeTips.SetToolTip(VbwBox, "电台视频带宽，需可写 CAT 通道。");
      ScopeTips.SetToolTip(HoldBtn, "冻结本地频谱与瀑布图；释放时重新读取电台设置。");
      ScopeTips.SetToolTip(PeakBtn, "本地峰值保持；右键可清除峰值历史。");
      ScopeTips.SetToolTip(WaterfallBtn, "显示或隐藏本地瀑布图。");
      ScopeTips.SetToolTip(AverageBox, "仅对本地频谱曲线进行完整 Sweep 平均；瀑布图不平均。");
      ScopeTips.SetToolTip(SmoothBox, "仅对频谱/峰值曲线进行频率方向平滑。");
      ScopeTips.SetToolTip(ZoomBox, "本地频谱缩放，不修改无线电 SPAN。");
      ScopeTips.SetToolTip(ReadbackBtn, "从 IC-9700 读取频谱设置，不将本地值当作已确认写入。");
      ScopeTips.SetToolTip(DiagnosticsBtn, UiLocalizationService.Get("Spectrum.TipDiagnostics"));
      var diagnosticsMenu =
        new ContextMenuStrip();
      diagnosticsMenu.Items.Add(
        "Spectrum diagnostics…",
        null,
        (_, _) => ShowSpectrumDiagnostics());
      diagnosticsMenu.Items.Add(
        SettingsLanguage.Text("刷新硬件滤波器读回", "Refresh hardware filter readback"),
        null, (_, _) => RefreshHardwareFilter());
      diagnosticsMenu.Items.Add(
        "Copy spectrum diagnostics",
        null,
        (_, _) =>
        {
          try
          {
            Clipboard.SetText(CreateDiagnosticsReport().FullText);
          }
          catch (System.Runtime.InteropServices.ExternalException)
          {
            StatusLabel.Text =
              UiLocalizationService.Get("Spectrum.ClipboardBusy");
          }
        });

      SettingsBtn.ContextMenuStrip =
        diagnosticsMenu;
      StatsLabel.ContextMenuStrip =
        diagnosticsMenu;
      StatsLabel.DoubleClick += (_, _) => ShowSpectrumDiagnostics();
      DiagnosticsBtn.Text = UiLocalizationService.Get("Spectrum.Diagnostics");
      var previousUpdating = UpdatingScopeControlUi;
      UpdatingScopeControlUi = true;
      try { IcomScope3DMenu.RefreshModes(DisplayModeBox, ctx.Settings.IcomLanSpectrum.DisplayMode); }
      finally { UpdatingScopeControlUi = previousUpdating; }
      ScopeTips.SetToolTip(DisplayModeBox, SettingsLanguage.Text("切换二维／三维频谱；不重启采集。", "Switch 2D/3D without restarting capture."));
      RefreshScopeDynamicWidths();
      FitToolbarsToWidth();
      DiagnosticsBtn.Width = 64;
      DiagnosticsBtn.Height = 24;
      DiagnosticsBtn.Dock = DockStyle.Fill;
      DiagnosticsBtn.Margin = new Padding(0);
      DiagnosticsBtn.Click += (_, _) => ShowSpectrumDiagnostics();
      DiagnosticsBtn.ContextMenuStrip = diagnosticsMenu;
      DiagnosticsBtn.FlatStyle = FlatStyle.Flat;
      DiagnosticsBtn.FlatAppearance.BorderColor = colors.Border;
      DiagnosticsBtn.BackColor = colors.Surface;
      DiagnosticsBtn.ForeColor = colors.Text;

      DisplayToolbar.Controls.Add(SettingsBtn);

      root.Controls.Add(toolbar, 0, 0);
      InitializeScopeFoldButton(colors);
      InitializeToolbarLayout();
      root.SizeChanged += (_, _) => FitToolbarsToWidth();
      Shown += (_, _) => FitToolbarsToWidth();
      DpiChanged += (_, _) =>
      {
        RefreshScopeDynamicWidths();
        UpdateScopeGroupMeasurements();
        FitToolbarsToWidth();
        UpdateStatusRow();
      };

      SpectrumView.Dock = DockStyle.Fill;
      SpectrumView.Margin = new Padding(0);
      SpectrumView.SpectrumPercentChanged += percent =>
      {
        ctx.Settings.IcomLanSpectrum.SpectrumHeightPercent =
          percent;
        ctx.Settings.SaveToFile();
      };

      SpectrumView.ZoomChanged += factor =>
      {
        int index =
          factor switch
          {
            1 => 0,
            2 => 1,
            4 => 2,
            8 => 3,
            _ => 4
          };

        if (ZoomBox.SelectedIndex ==
            index)
          return;

        UpdatingScopeControlUi = true;
        try
        {
          ZoomBox.SelectedIndex =
            index;
        }
        finally
        {
          UpdatingScopeControlUi = false;
        }
      };

      SpectrumView.TuneFrequencyRequested +=
        (frequencyHz, useRit) =>
        {
          if (!ctx.FrequencyControl.RadioLink.HasDownlink)
            return;

          bool tuned =
            ctx.FrequencyControl
              .TuneDownlinkToFrequency(
                frequencyHz,
                useRit,
                lightweightUi: true);

          if (!tuned)
            StatusLabel.Text =
              "Spectrum tune ignored: the target is not writable in the current RX model " +
              "(for example, manual correction is disabled or the target leaves the active CAT transverter band).";
        };

      SpectrumView.TuningCompleted +=
        () =>
        {
          ctx.FrequencyControl
            .CompleteDownlinkTuning();
          RefreshTuningOverlay();
        };

      root.Controls.Add(SpectrumView, 0, 1);

      StatusLabel.Dock = DockStyle.Fill;
      StatusLabel.TextAlign = ContentAlignment.MiddleLeft;
      StatusLabel.AutoEllipsis = true;
      StatusLabel.ForeColor = colors.Muted;
      StatusLabel.Text = UiLocalizationService.Get("Spectrum.StoppedHint");
      root.Controls.Add(StatusLabel, 0, 2);
      StatusLabel.TextChanged += (_, _) => UpdateStatusRow();
      UpdateStatusRow();

      StatsLabel.Dock = DockStyle.Fill;
      StatsLabel.Margin = new Padding(3, 0, 3, 0);
      StatsLabel.TextAlign = ContentAlignment.MiddleLeft;
      StatsLabel.AutoEllipsis = true;
      StatsLabel.ForeColor = colors.Muted;
      StatsLabel.Text = UiLocalizationService.Get("Spectrum.NotConnected");
      var statusBar = new TableLayoutPanel
      {
        Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
        Margin = Padding.Empty, Padding = Padding.Empty,
        BackColor = colors.Background
      };
      statusBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      statusBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
      statusBar.Controls.Add(StatsLabel, 0, 0);
      statusBar.Controls.Add(DiagnosticsBtn, 1, 0);
      root.Controls.Add(statusBar, 0, 3);
      IcomScopeStatusBarLayout.Apply(root.RowStyles[3], statusBar, DeviceDpi);
      DpiChanged += (_, _) =>
        IcomScopeStatusBarLayout.Apply(root.RowStyles[3], statusBar, DeviceDpi);

      Controls.Add(root);
    }

    private void LoadSettingsToUi()
    {
      IcomLanSpectrumSettings settings =
        ctx.Settings.IcomLanSpectrum;

      UpdatingScopeControlUi = true;
      try
      {
        ScopeBandBox.SelectedIndex = IsIc705Scope ? 1 :
          Math.Clamp(
            (int)settings.ScopeBand,
            0,
            2);

        FrameRouter.Select((IcomLanScopeBand)ScopeBandBox.SelectedIndex,
          ClearScopeDisplay, SpectrumView.PushFrame);

        ApplyScopeFocusLayout();
        SpectrumView.SetSpectrumPercent(
          settings.SpectrumHeightPercent);
        SpectrumView.SetWaterfallVisible(
          settings.ShowWaterfall);
        SpectrumView.SetGpuWaterfall(settings.UseGpuWaterfall);
        SpectrumView.SetDisplayMode(settings.DisplayMode);
        SpectrumView.SetCamera3D(settings.Camera);
        SpectrumView.SetSliceOpacity(settings.SurfaceSliceOpacityPercent);
        IcomScope3DMenu.RefreshModes(DisplayModeBox, settings.DisplayMode);
        SpectrumView.SetWaterfallDisplay(
          settings.WaterfallBrightness,
          settings.WaterfallContrast,
          settings.WaterfallPalette);

        int averageSweeps =
          settings.SpectrumAverageSweeps switch
          {
            <= 1 => 1,
            <= 2 => 2,
            <= 4 => 4,
            _ => 8
          };

        settings.SpectrumAverageSweeps =
          averageSweeps;
        SpectrumView.SetAverageSweeps(
          averageSweeps);
        AverageBox.SelectedIndex =
          averageSweeps switch
          {
            1 => 0,
            2 => 1,
            4 => 2,
            _ => 3
          };

        int smoothingBins =
          settings.SpectrumSmoothingBins switch
          {
            <= 1 => 1,
            <= 3 => 3,
            <= 5 => 5,
            _ => 9
          };

        settings.SpectrumSmoothingBins =
          smoothingBins;
        SpectrumView.SetSmoothingBins(
          smoothingBins);
        SmoothBox.SelectedIndex =
          smoothingBins switch
          {
            1 => 0,
            3 => 1,
            5 => 2,
            _ => 3
          };

        ZoomBox.SelectedIndex =
          SpectrumView.ZoomFactor switch
          {
            1 => 0,
            2 => 1,
            4 => 2,
            8 => 3,
            _ => 4
          };

        double referenceDb =
          NormalizeReferenceLevel(
            settings.ScopeReferenceLevelDb);

        settings.ScopeReferenceLevelDb =
          referenceDb;

        ReferenceBox.Value =
          (decimal)referenceDb;

        int speedIndex =
          Math.Clamp(
            (int)settings.ScopeSweepSpeed,
            0,
            2);

        settings.ScopeSweepSpeed =
          (IcomScopeSweepSpeed)speedIndex;

        SweepSpeedBox.SelectedIndex =
          speedIndex;

        int vbwIndex =
          Math.Clamp(
            (int)settings.ScopeVbw,
            0,
            1);
        settings.ScopeVbw =
          (IcomScopeVbw)vbwIndex;
        VbwBox.SelectedIndex =
          vbwIndex;

        ConfigureSpanEdgeControl(
          SpanEdgeShowsSpan);
      }
      finally
      {
        UpdatingScopeControlUi = false;
      }

      UpdateDisplayButtons();
      RefreshTuningOverlay();
      RefreshScopeGeometryUi();
    }

    private void SaveUiSettings()
    {
      ctx.Settings.IcomLanSpectrum.ScopeBand =
        (IcomLanScopeBand)Math.Clamp(
          ScopeBandBox.SelectedIndex,
          0,
          2);
      ctx.Settings.SaveToFile();
    }

    private void UpdateDisplayButtons()
    {
      SetToggleButtonState(
        HoldBtn,
        LocalHold);
      SetToggleButtonState(
        PeakBtn,
        PeakHold);
      SetToggleButtonState(
        WaterfallBtn,
        ctx.Settings.IcomLanSpectrum.ShowWaterfall);
    }

    private static void SetToggleButtonState(Button button, bool active)
    {
      var colors = ScopeUiColors.Current;
      button.UseVisualStyleBackColor = false;
      button.BackColor = active ? colors.Accent : colors.Surface;
      button.ForeColor = active ? colors.SelectedText : colors.Text;
    }

    private bool UsingSkyCatScopeSource =>
      ctx.Settings.IcomLanSpectrum.Source == IcomLanSpectrumSource.SkyCat;

    private bool UsingDirectLanSource =>
      ctx.Settings.IcomLanSpectrum.Source == IcomLanSpectrumSource.DirectLan;

    private void StartCapture()
    {
      if (Capture != null) return;
      if (ctx.Settings.Cat.RadioReleased && (UsingSkyCatScopeSource ||
          (UsingDirectLanSource && ctx.Settings.Cat.Embedded.NativeWlan)))
      {
        StatusLabel.Text = "SkyCAT radio released; re-enable CAT in Settings before starting this shared radio source.";
        return;
      }

      if (LocalHold)
      {
        LocalHold = false;
        FrameRouter.SetHold(false);
        SpectrumView.SetHold(false);
        UpdateDisplayButtons();
      }

      IcomLanSpectrumSettings settings = ctx.Settings.IcomLanSpectrum;
      ApplyScopeFocusLayout();
      lock (meterStateSync) meterState = new IcomMeterSnapshot();
      NextCatMeterPollUtc = DateTime.MinValue;
      CatMeterPollIndex = 0;
      Interlocked.Exchange(ref LastCatMeterReadbackTicks, 0);

      if (UsingDirectLanSource &&
          (string.IsNullOrWhiteSpace(settings.RadioAddress) ||
           string.IsNullOrWhiteSpace(settings.DirectLanUsername) ||
           string.IsNullOrEmpty(settings.DirectLanPassword)))
      {
        StatusLabel.Text =
          "Direct LAN requires Radio IPv4 address, Direct LAN username and Direct LAN password in Settings.";
        return;
      }

      // The authenticated Direct LAN media session lives in Context.
      // Visual START/STOP reattaches its scope events without logging out
      // the radio or reopening Windows audio endpoints.
      IcomLanSpectrumCapture capture = UsingDirectLanSource
        ? (ctx.DirectLanMediaOwner ??= new IcomDirectLanMediaOwner(ctx)).GetOrStart()
        : new IcomLanSpectrumCapture(
            settings.RadioAddress,
            settings.SerialPort,
            useSkyCatStream: UsingSkyCatScopeSource,
            skyCatScopePort: settings.SkyCatScopePort,
            autoDiscoverCivPort: false,
            radioModel: settings.RadioModel);

      int epoch = Interlocked.Increment(ref ScopeCaptureEpoch);
      FrameRouter.Start(epoch, ClearScopeDisplay);
      primaryFrameHandler = frame => Capture_ScopeFrameReceived(frame, epoch);
      capture.ScopeFrameReceived += primaryFrameHandler;
      capture.StatusChanged += Capture_StatusChanged;
      if (!capture.IsDirectLan)
        capture.AudioFrameReceived += Capture_AudioFrameReceived;
      capture.MeterReceived += Capture_MeterReceived;

      Capture = capture;
      // SkyCAT can receive serial-style multi-division 27 00 frames from the
      // Remote Utility path. Observe the RS-BA1 LAN C1 transport independently
      // and prefer current combined LAN sweeps when they are actually present;
      // otherwise keep the SkyCAT TCP stream as the fallback. Division count is a
      // wire-format distinction here, not an assumed frame-rate bottleneck.
      if (UsingSkyCatScopeSource)
      {
        var nativeLan = new IcomLanSpectrumCapture(
          settings.RadioAddress,
          settings.SerialPort,
          useSkyCatStream: false,
          skyCatScopePort: settings.SkyCatScopePort,
          autoDiscoverCivPort: true,
          radioModel: settings.RadioModel);

        nativeFrameHandler = frame => QueueScopeRender(frame, epoch);
        nativeLan.ScopeFrameReceived += nativeFrameHandler;
        NativeLanAssistCapture = nativeLan;
      }
      LastScopeFrames = 0;
      LastScopeUpdates = 0;
      LastRateTime = DateTime.UtcNow;
      ScopeFps = 0;
      WaveformUpdateFps = 0;
      FreshPaintFps = 0;
      LastFreshPaintCount = SpectrumView.PaintMetrics.FreshPaintCount;
      SpectrumView.PaintMetrics.ResetWindow();
      WaterfallDeliveryFps = 0;
      LastProcessedSweeps = SpectrumView.ProcessedSweeps;
      LastGeometryUiScope = byte.MaxValue;
      LastGeometryUiMode = byte.MaxValue;
      LastGeometryUiA = -1;
      LastGeometryUiB = -1;
      LastStatsUsedNativeLan = false;
      ScopeReadbackCompletedForSession = false;
      ScopeReadbackRequestedForSession = false;
      ScopeReadbackAttempts = 0;
      LastScopeReadbackRequestUtc = DateTime.MinValue;
      PendingControlSettingsApply = false;
      LastScopeReadback = null;
      LastScopeReadbackUtc = null;
      PendingScopeControls.Clear();
      UnconfirmedScopeControlCount = 0;
      LastFixedEdgeConfirmationRequestUtc = DateTime.MinValue;
      LastScopeControlBackend = null;

      StartStopBtn.Text = "STOP";
      StatusLabel.Text = settings.Source switch
      {
        IcomLanSpectrumSource.DirectLan =>
          $"Authenticating experimental Direct LAN session to {settings.RadioAddress}:{settings.DirectLanControlPort}...",
        IcomLanSpectrumSource.RsBa1 =>
          "Starting WinDivert passive RS-BA1 LAN capture...",
        _ =>
          $"Starting SkyCAT scope control with native LAN assist and TCP/{settings.SkyCatScopePort} fallback..."
      };

      NativeLanAssistCapture?.Start();
      capture.Start();

      LastScopeControlBackend =
        ctx.CatControl
          .GetIcomScopeControlBackend();
      EnsureIndependentSkyCatControl();

      // Enabling scope output is required to obtain waveform data, but do
      // not push saved MODE/SPAN/EDGE/REF/SPEED/VBW values on startup. Query
      // the radio first so merely opening the spectrum cannot overwrite the
      // operator's current front-panel scope state.
      RequestScopeOutputIfDue(
        force: true);

      if (CanReadScopeViaSkyCat())
        RequestInitialScopeReadbackIfNeeded();
    }

    private void StopCapture(bool terminateDirectLanMedia = false)
    {
      IcomLanSpectrumCapture? capture = Capture;
      if (capture == null) return;

      IcomLanSpectrumCapture? nativeLan = NativeLanAssistCapture;
      Capture = null;
      NativeLanAssistCapture = null;
      FrameRouter.Stop(Interlocked.Increment(ref ScopeCaptureEpoch), ClearScopeDisplay);

      if (nativeLan != null)
      {
        if (nativeFrameHandler != null) nativeLan.ScopeFrameReceived -= nativeFrameHandler;
        nativeFrameHandler = null;
        nativeLan.Dispose();
      }

      if (primaryFrameHandler != null) capture.ScopeFrameReceived -= primaryFrameHandler;
      primaryFrameHandler = null;
      capture.StatusChanged -= Capture_StatusChanged;
      capture.AudioFrameReceived -= Capture_AudioFrameReceived;
      capture.MeterReceived -= Capture_MeterReceived;
      bool preserveAudio = ReleaseSpectrumCaptureMedia(
        capture, terminateDirectLanMedia);
      CloseIndependentSkyCatControl();
      lock (meterStateSync) meterState = new IcomMeterSnapshot();
      NextCatMeterPollUtc = DateTime.MinValue;
      CatMeterPollIndex = 0;
      ctx.Presentation.UpdateIcomDirectLanMeterBar();
      if (!preserveAudio)
        ctx.IfAf?.NetworkIfDisconnected();

      // A stopped capture is a complete acquisition-session boundary. Cancel
      // unsent scope-only CAT writes, but leave ordinary RX/TX/PTT CAT state
      // untouched because the radio-control engine has a longer lifetime.
      ctx.CatControl.CancelIcomScopeRequests();

      // Do not carry receiver caches, AUTO selection, HOLD state, or controller
      // rate-limit state into a later source/session.
      ScopeController.Reset();
      PendingEdgeSyncScope = -1;
      ScopeReadbackCompletedForSession = false;
      ScopeReadbackRequestedForSession = false;
      ScopeReadbackAttempts = 0;
      LastScopeReadbackRequestUtc = DateTime.MinValue;
      PendingControlSettingsApply = false;
      LastScopeReadback = null;
      LastScopeReadbackUtc = null;
      PendingScopeControls.Clear();
      UnconfirmedScopeControlCount = 0;
      LastFixedEdgeConfirmationRequestUtc = DateTime.MinValue;
      LastScopeControlBackend = null;
      LastDiagnosticsText =
        "Spectrum diagnostics are not available while capture is stopped.";
      // The ingress session and processing generation were retired above.
      LastGeometryUiScope = byte.MaxValue;
      LastGeometryUiMode = byte.MaxValue;
      LastGeometryUiA = -1;
      LastGeometryUiB = -1;

      if (LocalHold)
      {
        LocalHold = false;
        FrameRouter.SetHold(false);
        SpectrumView.SetHold(false);
      }

      UpdateDisplayButtons();
      RefreshScopeGeometryUi();

      StartStopBtn.Text = "START";
      StatusLabel.Text = preserveAudio
        ? "频谱显示已停止；Direct LAN 接收/发射音频会话保持连接。"
        : "频谱采集已停止。";
      StatsLabel.Text = "未连接 · 0.0 帧/s · 控制未同步";
    }

    private bool ReleaseSpectrumCaptureMedia(
      IcomLanSpectrumCapture capture, bool terminateDirectLanMedia)
    {
      bool keepAudio = capture.IsDirectLan && !terminateDirectLanMedia &&
        (capture.ExternalCatPipeName != null || IcomDirectLanMediaOwner.PreserveAudioOnScopeStop(
          IcomLanSpectrumSource.DirectLan, ctx.Settings.IcomDirectLan));
      if (capture.IsDirectLan)
      {
        if (!keepAudio) ctx.DirectLanMediaOwner?.Stop();
      }
      else
        capture.Dispose();
      return keepAudio;
    }

    private void ClearScopeDisplay()
    {
      ScopeFrameMailbox.Clear();
      SpectrumView.Clear();
    }

    private void Capture_AudioFrameReceived(
      int sampleRate, IcomLanLpcmAudioCodec.RxFrame frame)
    {
      // Non-Direct LAN capture fallback. Direct LAN audio is owned by
      // Context and remains active when the spectrum panel is closed.
      ctx.IfAf?.AcceptNetworkIfAudio(sampleRate, frame);
    }

    private void Capture_MeterReceived(IcomMeterReading reading)
    {
      lock (meterStateSync)
        meterState = meterState.With(reading, DateTime.UtcNow);
    }

    private void CatControl_IcomMeterReadbackReceived(IcomMeterReading reading)
    {
      if (ctx.Settings.IcomLanSpectrum.Source == IcomLanSpectrumSource.DirectLan)
      {
        Interlocked.Exchange(ref LastCatMeterReadbackTicks, DateTime.UtcNow.Ticks);
        Capture_MeterReceived(reading);
      }
    }

    private void PollIcomMetersViaCatIfDue()
    {
      if (Capture == null ||
          ctx.Settings.IcomLanSpectrum.Source != IcomLanSpectrumSource.DirectLan ||
          !ctx.Settings.IcomDirectLan.Meters.Enabled ||
          !ctx.CatControl.HasIcomMeterReadbackBackend ||
          DateTime.UtcNow < NextCatMeterPollUtc)
        return;

      IcomDirectLanMeterSettings options = ctx.Settings.IcomDirectLan.Meters;
      bool transmitting = ctx.CatControl.Tx?.Ptt == true ||
                          ctx.CatControl.Rx?.Ptt == true;
      IcomMeterKind? kind = IcomMeterPollingPolicy.Choose(
        options, transmitting, CatMeterPollIndex);
      if (kind.HasValue &&
          ctx.CatControl.RequestIcomMeterReadback(kind.Value))
      {
        CatMeterPollIndex++;
        // This poll is driven by the 500-ms UI clock, never a tight loop
        // that could monopolize the CAT owner during satellite Doppler.
        NextCatMeterPollUtc = DateTime.UtcNow.AddMilliseconds(
          Math.Clamp(options.PollIntervalMs, 500, 2000));
      }
    }

    private void Capture_ScopeFrameReceived(IcomScopeFrame frame, int epoch)
    {
      // Prefer current native combined LAN sweeps to serial-style fallback.
      DateTime? nativeLast = NativeLanAssistCapture?.LastScopeFrameUtc;
      if (nativeLast != null &&
          (DateTime.UtcNow - nativeLast.Value).TotalSeconds < 0.75) return;
      QueueScopeRender(frame, epoch);
    }

    private void QueueScopeRender(IcomScopeFrame frame, int epoch)
    {
      if (!IsHandleCreated || IsDisposed || Disposing) return;
      if (!FrameRouter.Offer(epoch, frame, SpectrumView.PushFrame, ScopeFrameMailbox.Offer)) return;
      try
      {
        BeginInvoke((Action)(() =>
        {
          if (IsDisposed || epoch != ScopeCaptureEpoch) return;
          IcomScopeFrame[] frames = ScopeFrameMailbox.TakeAll();
          if (Capture == null || LocalHold) return;
          foreach (IcomScopeFrame item in frames) PendingScopeControls.ObserveFrame(item);
          if (ScopeState.LatestSelectedFrame is { } selected)
          {
            SynchronizePendingEdgeIfNeeded(selected);
            RefreshScopeGeometryAfterBatch();
          }
        }));
      }
      catch (InvalidOperationException)
      {
        ScopeFrameMailbox.Clear();
      }
    }

    private void RefreshScopeGeometryAfterBatch()
    {
      var frame = ScopeState.LatestSelectedFrame;
      if (frame == null) return;
      // Center-mode Doppler only moves the axis drawn by the view. The
      // toolbar displays half-span, so it needs no full control refresh
      // for changes in center frequency. The 500-ms status timer still
      // updates controls and tuning readback, and real mode/span changes
      // remain immediate.
      if (LastGeometryUiScope != frame.Scope ||
          LastGeometryUiMode != frame.Mode ||
          LastGeometryUiB != frame.FrequencyBHz ||
          (frame.Mode != (byte)IcomScopeMode.Center &&
           LastGeometryUiA != frame.FrequencyAHz))
      {
        LastGeometryUiScope = frame.Scope;
        LastGeometryUiMode = frame.Mode;
        LastGeometryUiA = frame.FrequencyAHz;
        LastGeometryUiB = frame.FrequencyBHz;
        RefreshScopeGeometryUi();
      }
    }

    private void SynchronizePendingEdgeIfNeeded(
      IcomScopeFrame frame)
    {
      if (PendingEdgeSyncScope != -2 &&
          PendingEdgeSyncScope !=
            frame.Scope)
        return;

      PendingEdgeSyncScope = -1;

      if (!CanSendScopeControl() ||
          (frame.Mode !=
             (byte)IcomScopeMode.Fixed &&
           frame.Mode !=
             (byte)IcomScopeMode.ScrollFixed))
        return;

      IcomLanSpectrumSettings settings =
        ctx.Settings.IcomLanSpectrum;

      ScopeController.RequestControl(
        settings.Source,
        ScopeControlPath(settings),
        IcomScopeControlRequest.ForEdge(
          frame.Scope,
          Math.Clamp(
            settings.ScopeEdgeNumber,
            1,
            (IsIc705Scope ? 3 : 4))));
    }

    private void RefreshScopeGeometryUi()
    {
      IcomScopeFrame? frame =
        ScopeState.LatestSelectedFrame;

      if (frame == null)
      {
        // Register readback can populate MODE/SPAN before a waveform arrives.
        UpdatingScopeControlUi = true;
        try
        {
          if (TryGetControlScope(out byte scope) &&
              LastScopeReadback is { } readback)
          {
            bool main = scope == 0;
            bool hasMode = readback.HasField(main ? "MAIN.MODE" : "SUB.MODE");
            if (hasMode)
            {
              IcomScopeMode mode = main ? readback.MainMode : readback.SubMode;
              SetRadioSelectedIndex(ScopeModeBox, (int)mode);
              bool showSpan = mode is IcomScopeMode.Center or
                IcomScopeMode.ScrollCenter;
              ConfigureSpanEdgeControl(showSpan);
              if (showSpan && readback.HasField(
                    main ? "MAIN.SPAN" : "SUB.SPAN"))
              {
                long span = main ? readback.MainSpanHz : readback.SubSpanHz;
                int index = Array.IndexOf(ScopeSpanValues, span);
                if (index >= 0)
                  SetRadioSelectedIndex(SpanEdgeBox, index);
              }
              else if (!showSpan && readback.HasField(
                         main ? "MAIN.EDGE" : "SUB.EDGE"))
              {
                int edge = main ? readback.MainEdge : readback.SubEdge;
                SetRadioSelectedIndex(SpanEdgeBox,
                  Math.Clamp(edge, 1, 4) - 1);
              }
            }
          }
        }
        finally
        {
          UpdatingScopeControlUi = false;
        }

        GeometryLabel.Text = TryGetControlScope(out _)
          ? "Waiting for scope waveform"
          : "Select MAIN or SUB to control scope";
        UpdateScopeControlAvailability();
        return;
      }

      IcomScopeGeometry geometry =
        frame.Geometry;

      UpdatingScopeControlUi = true;
      try
      {
        byte displayedMode = frame.Mode;
        if (PendingScopeControls.TryGet(
              frame.Scope, IcomScopeControlKind.Mode,
              out IcomScopeControlRequest pendingMode))
          displayedMode = (byte)pendingMode.Mode;

        SetRadioSelectedIndex(
          ScopeModeBox,
          displayedMode <= (byte)IcomScopeMode.ScrollFixed
            ? displayedMode : -1);

        bool spanMode =
          displayedMode is
            (byte)IcomScopeMode.Center or
            (byte)IcomScopeMode.ScrollCenter;

        ConfigureSpanEdgeControl(
          spanMode);

        if (spanMode)
        {
          long actualOrRequestedSpan = geometry.SpanHz;
          if (PendingScopeControls.TryGet(
                frame.Scope, IcomScopeControlKind.Span,
                out IcomScopeControlRequest pendingSpan))
            actualOrRequestedSpan = pendingSpan.SpanHz;

          int spanIndex = Array.IndexOf(
            ScopeSpanValues, actualOrRequestedSpan);
          if (spanIndex >= 0)
            SetRadioSelectedIndex(SpanEdgeBox, spanIndex);
        }
        else
        {
          int actualOrRequestedEdge =
            ctx.Settings.IcomLanSpectrum.ScopeEdgeNumber;
          if (PendingScopeControls.TryGet(
                frame.Scope, IcomScopeControlKind.Edge,
                out IcomScopeControlRequest pendingEdge))
            actualOrRequestedEdge = pendingEdge.EdgeNumber;

          SetRadioSelectedIndex(
            SpanEdgeBox,
            Math.Clamp(actualOrRequestedEdge, 1, 4) - 1);
        }

        if (!ReferenceBox.ContainsFocus)
        {
          decimal desiredReference =
            (decimal)NormalizeReferenceLevel(
              ctx.Settings.IcomLanSpectrum.ScopeReferenceLevelDb);
          if (ReferenceBox.Value != desiredReference)
            ReferenceBox.Value = desiredReference;
        }

        SetRadioSelectedIndex(
          SweepSpeedBox,
          Math.Clamp((int)ctx.Settings.IcomLanSpectrum
            .ScopeSweepSpeed, 0, 2));

        SetRadioSelectedIndex(
          VbwBox,
          Math.Clamp((int)ctx.Settings.IcomLanSpectrum
            .ScopeVbw, 0, 1));

      }
      finally
      {
        UpdatingScopeControlUi = false;
      }

      if (!geometry.IsValid)
      {
        GeometryLabel.Text =
          "Frequency geometry unavailable";
        UpdateScopeControlAvailability();
        return;
      }

      long displayOffsetHz =
        GetScopeDisplayFrequencyOffsetHz(
          frame.Scope);

      GeometryLabel.Text =
        frame.Mode ==
          (byte)IcomScopeMode.Center
          ? FormatHalfSpan(
              geometry.SpanHz)
          : $"{FormatToolbarFrequency(checked(geometry.LowerFrequencyHz + displayOffsetHz))} — " +
            $"{FormatToolbarFrequency(checked(geometry.UpperFrequencyHz + displayOffsetHz))}";

      // Show the hardware-reported width separately from the operator's
      // requested width while SkyCAT is still awaiting confirmation.
      if (PendingScopeControls.TryGet(
            frame.Scope, IcomScopeControlKind.Span,
            out IcomScopeControlRequest pendingGeometrySpan))
        GeometryLabel.Text +=
          $" · {FormatSpanChoice(pendingGeometrySpan.SpanHz)} pending";

      ScopeTips.SetToolTip(SpanEdgeBox, GeometryLabel.Text);
      UpdateScopeControlAvailability();
    }

    private static void SetRadioSelectedIndex(
      ComboBox box, int selectedIndex)
    {
      // Native Win32 ComboBox selection can change as the user navigates
      // the expanded list. Never overwrite it from an asynchronous
      // 27 00 frame or stale register readback during active editing.
      if (IcomScopeUiSelectionPolicy.ShouldWriteRemoteSelection(
            box.DroppedDown, box.ContainsFocus,
            box.SelectedIndex, selectedIndex))
        box.SelectedIndex = selectedIndex;
    }

    private void ConfigureSpanEdgeControl(
      bool showSpan,
      bool operatorInitiated = false)
    {
      // A mode/edge readback must never clear the actual dropdown Items
      // while the user is hovering/selecting one of its entries.
      if (!operatorInitiated &&
          (SpanEdgeBox.DroppedDown || ScopeModeBox.DroppedDown))
        return;

      if (SpanEdgeBox.Items.Count > 0 &&
          SpanEdgeShowsSpan == showSpan)
        return;

      SpanEdgeShowsSpan =
        showSpan;
      FixedEdgeEditBtn.Visible =
        !showSpan;

      bool previousUpdating =
        UpdatingScopeControlUi;
      UpdatingScopeControlUi = true;

      try
      {
        SpanEdgeBox.Items.Clear();

        if (showSpan)
        {
          foreach (long span in
                   ScopeSpanValues)
            SpanEdgeBox.Items.Add(
              FormatSpanChoice(span));
        }
        else
        {
          SpanEdgeBox.Items.AddRange(IsIc705Scope ? new object[] { "EDGE 1", "EDGE 2", "EDGE 3" } :
            new object[]
            {
              "EDGE 1",
              "EDGE 2",
              "EDGE 3",
              "EDGE 4"
            });

          SpanEdgeBox.SelectedIndex =
            Math.Clamp(
              ctx.Settings.IcomLanSpectrum
                .ScopeEdgeNumber,
              1,
              (IsIc705Scope ? 3 : 4)) - 1;
        }
      }
      finally
      {
        UpdatingScopeControlUi =
          previousUpdating;
      }
      RefreshScopeDynamicWidths();
      UpdateScopeGroupMeasurements();
      FitToolbarsToWidth();
    }

    private bool TryGetControlScope(out byte scope)
    {
      if (IsIc705Scope) { scope = 0; return true; }
      return IcomScopeControlTarget.TryResolve(
        ScopeState.SelectedBand,
        ScopeState.LatestSelectedFrame,
        LastScopeReadback,
        out scope);
    }

    private IcomRadioProfile ScopeFilterProfile => ctx.Settings.IcomLanSpectrum.RadioModel switch
    {
      IcomScopeRadioModel.Ic705 => IcomRadioProfiles.Ic705,
      IcomScopeRadioModel.Ic905 => IcomRadioProfiles.Ic905,
      _ => IcomRadioProfiles.Ic9700
    };

    private CatControlEngine? FilterBackend =>
      ctx.CatControl.Rx?.SupportsIcomFilter(ScopeFilterProfile)==true ? ctx.CatControl.Rx :
      ctx.CatControl.Tx?.SupportsIcomFilter(ScopeFilterProfile)==true ? ctx.CatControl.Tx : null;

    private IcomScopeHardwareFilter? ReadHardwareFilter()
    {
      if(Capture==null) return null;
      if(Capture.IsDirectLan) return Capture.HardwareFilter;
      if(FilterBackend is { } cat) return cat.RequestIcomFilter(ScopeFilterProfile);
      SkyCatScopeControl?.RequestFilter();
      return SkyCatScopeControl?.HardwareFilter;
    }

    private void RefreshHardwareFilter()
    {
      if(Capture==null) return;
      if(Capture.IsDirectLan) Capture.RefreshHardwareFilter();
      else if(FilterBackend is { } cat) cat.RefreshHardwareFilter();
      else SkyCatScopeControl?.RefreshHardwareFilter();
    }

    private bool IsIc705Scope => ctx.Settings.IcomLanSpectrum.RadioModel == IcomScopeRadioModel.Ic705;

    private IcomScopeControlPath ScopeControlPath(IcomLanSpectrumSettings settings) =>
      Capture?.ExternalCatPipeName != null && settings.ControlPath != IcomScopeControlPath.ReadOnly
        ? IcomScopeControlPath.SkyCat : settings.ControlPath;

    private bool IsSkyCatScopeControlConfigured()
    {
      IcomLanSpectrumSettings settings =
        ctx.Settings.IcomLanSpectrum;

      return Capture != null &&
        IcomScopeController.ResolveControlPath(
          settings.Source, ScopeControlPath(settings)) ==
          IcomScopeControlPath.SkyCat;
    }

    private bool SkyCatScopeConnectionAvailable =>
      ctx.CatControl.HasIcomScopeControlBackend ||
      SkyCatScopeControl?.IsReady == true;

    private bool CanUseSkyCatScopeControl() =>
      (IsIc705Scope || ctx.Settings.IcomLanSpectrum.RadioModel == IcomScopeRadioModel.Ic9700) &&
      IsSkyCatScopeControlConfigured() &&
      SkyCatScopeConnectionAvailable;

    private bool CanReadScopeViaSkyCat() =>
      Capture != null &&
      (IsIc705Scope || ctx.Settings.IcomLanSpectrum.RadioModel == IcomScopeRadioModel.Ic9700) &&
      SkyCatScopeConnectionAvailable;

    private void CloseIndependentSkyCatControl()
    {
      if (SkyCatScopeControl != null)
      {
        SkyCatScopeControl.ReadbackReceived -= CatControl_IcomScopeReadbackReceived;
        SkyCatScopeControl.FixedEdgeReceived -= CatControl_IcomFixedEdgeReadbackReceived;
        SkyCatScopeControl.Dispose();
        SkyCatScopeControl = null;
      }
      LastIndependentSkyCatReady = false;
    }

    internal void ReleaseSkyCatSession()
    {
      if (Capture?.ExternalCatPipeName != null || UsingSkyCatScopeSource)
      {
        StopCapture(terminateDirectLanMedia: true);
        return;
      }
      // A passive spectrum source can keep displaying without a control
      // socket. Detach that socket without stopping the independent receiver.
      CloseIndependentSkyCatControl();
    }

    private void EnsureIndependentSkyCatControl()
    {
      IcomLanSpectrumSettings settings = ctx.Settings.IcomLanSpectrum;
      if (ctx.Settings.Cat.RadioReleased || Capture == null || SkyCatScopeControl != null ||
          (IcomScopeController.ResolveControlPath(
            settings.Source, ScopeControlPath(settings)) != IcomScopeControlPath.SkyCat) ||
          FilterBackend != null)
        return;

      // An embedded SkyCAT process may not have opened its listener yet.
      // Resolve its configured port once and let the client connect/retry.
      int port = ctx.Settings.Cat.Embedded.Enabled
        ? ctx.Settings.Cat.Embedded.CatPort
        : settings.SkyCatControlPort;
      if (port is < 1 or > 65535)
      {
        StatusLabel.Text = UiLocalizationService.Get("Spectrum.InvalidSkycatPort");
        return;
      }
      SkyCatScopeControl = new IcomSkyCatScopeClient(port,ScopeFilterProfile);
      SkyCatScopeControl.ReadbackReceived += CatControl_IcomScopeReadbackReceived;
      SkyCatScopeControl.FixedEdgeReceived += CatControl_IcomFixedEdgeReadbackReceived;
      SkyCatScopeControl.Start();
    }

    private bool RequestSkyCatScopeReadback(bool restart = false) =>
      ctx.CatControl.GetIcomScopeControlBackend() != null
        ? ctx.CatControl.RequestIcomScopeReadback(restart)
        : SkyCatScopeControl?.RequestReadback(restart) == true;

    private bool RequestSkyCatFixedEdgeReadback(int range, int edge) =>
      ctx.CatControl.GetIcomScopeControlBackend() != null
        ? ctx.CatControl.RequestIcomFixedEdgeReadback(range, edge)
        : SkyCatScopeControl?.RequestFixedEdgeReadback(range, edge) == true;


    private bool CanSendScopeControl()
    {
      IcomLanSpectrumSettings settings = ctx.Settings.IcomLanSpectrum;
      IcomScopeControlPath path = IcomScopeController.ResolveControlPath(
        settings.Source, ScopeControlPath(settings));
      return path switch
      {
        IcomScopeControlPath.SkyCat => CanUseSkyCatScopeControl(),
        IcomScopeControlPath.DirectLan =>
          Capture?.HasDirectScopeControl == true &&
          settings.RadioModel == IcomScopeRadioModel.Ic9700,
        _ => false
      };
    }

    private void UpdateScopeControlAvailability()
    {
      // A complete waveform is not a register ACK: use the authenticated
      // native queue for writes and optional independent SkyCAT readback.
      bool writeReady = !LocalHold && CanSendScopeControl();
      ScopeBandBox.Enabled = !LocalHold && !IsIc705Scope;
      bool enabled = writeReady && TryGetControlScope(out _);
      ScopeModeBox.Enabled =
        enabled;
      SpanEdgeBox.Enabled =
        enabled &&
        ScopeModeBox.SelectedIndex >= 0;
      FixedEdgeEditBtn.Enabled =
        enabled &&
        !SpanEdgeShowsSpan &&
        ScopeState.LatestSelectedFrame != null;
      ReferenceBox.Enabled =
        enabled;
      SweepSpeedBox.Enabled =
        enabled;
      VbwBox.Enabled =
        enabled;
      ReadbackBtn.Enabled =
        !LocalHold &&
        CanReadScopeViaSkyCat();
    }

    private void RequestInitialScopeReadbackIfNeeded()
    {
      if (LocalHold ||
          ScopeReadbackCompletedForSession ||
          !CanUseSkyCatScopeControl() ||
          !CanReadScopeViaSkyCat() ||
          ScopeReadbackAttempts >= MaxInitialScopeReadbackAttempts)
        return;

      if (ScopeReadbackRequestedForSession)
      {
        if (DateTime.UtcNow - LastScopeReadbackRequestUtc <
            ScopeReadbackRetryDelay)
          return;
        ScopeReadbackRequestedForSession = false;
      }

      RequestScopeReadback();
      UpdateScopeControlAvailability();
    }

    private void RequestScopeReadback(bool restart = false)
    {
      if (LocalHold ||
          !CanReadScopeViaSkyCat())
        return;

      if (RequestSkyCatScopeReadback(restart))
      {
        ScopeReadbackRequestedForSession = true;
        LastScopeReadbackRequestUtc = DateTime.UtcNow;
        ScopeReadbackAttempts++;
        StatusLabel.Text =
          "Reading IC-9700 scope settings through SkyCAT…";
      }
    }

    private void CatControl_IcomScopeReadbackReceived(
      IcomScopeReadbackState state)
    {
      if (IsDisposed ||
          Disposing)
        return;

      try
      {
        BeginInvoke(
          (Action)(() =>
          {
            if (!IsDisposed &&
                !LocalHold)
              ApplyScopeReadback(
                state);
          }));
      }
      catch (InvalidOperationException)
      {
        // Panel is closing.
      }
    }

    private void ApplyScopeReadback(
      IcomScopeReadbackState state)
    {
      // Only matched values confirm queued controls; late readbacks must
      // not overwrite newer operator choices while awaiting radio ACK.
      PendingScopeControls.ObserveReadback(state);
      LastScopeReadback =
        state;
      LastScopeReadbackUtc =
        DateTime.UtcNow;

      IcomLanSpectrumSettings settings =
        ctx.Settings.IcomLanSpectrum;

      bool applyPendingSettings =
        PendingControlSettingsApply;

      ScopeReadbackCompletedForSession =
        true;
      ScopeReadbackRequestedForSession = true;
      ScopeReadbackAttempts = 0;

      // A partial reply may omit SELECT. Its parser supplies a neutral
      // placeholder, not a confirmed radio receiver selection. Use the
      // displayed waveform receiver or an actual SELECT readback only.
      bool hasActiveScope = TryGetControlScope(out byte activeScope);
      if (!hasActiveScope && state.HasField("SELECT"))
      {
        activeScope = state.SelectedScope;
        hasActiveScope = true;
      }

      if (!applyPendingSettings)
      {
        if (hasActiveScope && activeScope == 1)
        {
          if (state.HasField("SUB.EDGE") &&
              !PendingScopeControls.TryGet(
                1, IcomScopeControlKind.Edge, out _))
            settings.ScopeEdgeNumber = state.SubEdge;
          if (state.HasField("SUB.REF") &&
              !PendingScopeControls.TryGet(
                1, IcomScopeControlKind.ReferenceLevel, out _))
            settings.ScopeReferenceLevelDb = state.SubReferenceDb;
          if (state.HasField("SUB.SPEED") &&
              !PendingScopeControls.TryGet(
                1, IcomScopeControlKind.SweepSpeed, out _))
            settings.ScopeSweepSpeed = state.SubSpeed;
          if (state.HasField("SUB.VBW") &&
              !PendingScopeControls.TryGet(
                1, IcomScopeControlKind.Vbw, out _))
            settings.ScopeVbw = state.SubVbw;
        }
        else if (hasActiveScope)
        {
          if (state.HasField("MAIN.EDGE") &&
              !PendingScopeControls.TryGet(
                0, IcomScopeControlKind.Edge, out _))
            settings.ScopeEdgeNumber = state.MainEdge;
          if (state.HasField("MAIN.REF") &&
              !PendingScopeControls.TryGet(
                0, IcomScopeControlKind.ReferenceLevel, out _))
            settings.ScopeReferenceLevelDb = state.MainReferenceDb;
          if (state.HasField("MAIN.SPEED") &&
              !PendingScopeControls.TryGet(
                0, IcomScopeControlKind.SweepSpeed, out _))
            settings.ScopeSweepSpeed = state.MainSpeed;
          if (state.HasField("MAIN.VBW") &&
              !PendingScopeControls.TryGet(
                0, IcomScopeControlKind.Vbw, out _))
            settings.ScopeVbw = state.MainVbw;
        }

        if (state.HasField("TX"))
          settings.ScopeDuringTx = state.ScopeDuringTx;
        if (state.HasField("CENTER"))
          settings.ScopeCenterType = state.CenterType;
        if (state.HasField("MARKER"))
          settings.ScopeMarkerPosition = state.MarkerPosition;

        // Preserve existing settings when an individual CI-V query is
        // rejected by older IC-9700 firmware; never apply filler defaults.
        ctx.Settings.SaveToFile();
      }

      UpdatingScopeControlUi = true;
      try
      {
        if (!ReferenceBox.ContainsFocus)
        {
          decimal referenceValue =
            (decimal)NormalizeReferenceLevel(
              settings.ScopeReferenceLevelDb);
          if (ReferenceBox.Value != referenceValue)
            ReferenceBox.Value = referenceValue;
        }

        SetRadioSelectedIndex(
          SweepSpeedBox,
          Math.Clamp((int)settings.ScopeSweepSpeed, 0, 2));
        SetRadioSelectedIndex(
          VbwBox,
          Math.Clamp((int)settings.ScopeVbw, 0, 1));

        if (!SpanEdgeShowsSpan)
          SetRadioSelectedIndex(
            SpanEdgeBox,
            Math.Clamp(settings.ScopeEdgeNumber, 1, (IsIc705Scope ? 3 : 4)) - 1);
      }
      finally
      {
        UpdatingScopeControlUi = false;
      }

      RefreshScopeGeometryUi();

      if (applyPendingSettings)
      {
        PendingControlSettingsApply =
          false;
        ScopeReadbackRequestedForSession =
          false;
        QueueSavedScopeControlsIfWritable();
        StatusLabel.Text =
          "IC-9700 scope state read first; applying the pending explicit spectrum-control changes.";
      }
      else
      {
        string receiver = hasActiveScope
          ? (activeScope == 1 ? "SUB" : "MAIN")
          : "receiver not confirmed";
        StatusLabel.Text =
          state.IsPartial
            ? $"IC-9700 partial scope readback ({receiver}, {state.FieldsPresent?.Count ?? 0}/16); missing fields remain unchanged."
            : $"IC-9700 scope readback synchronized ({receiver}).";
      }
    }

    private void SendScopeControlToBothReceivers(
      Func<byte, IcomScopeControlRequest> requestFactory,
      string description)
    {
      bool main =
        SendScopeControl(
          requestFactory(0),
          $"MAIN {description}");

      bool sub =
        SendScopeControl(
          requestFactory(1),
          $"SUB {description}");

      if (main || sub)
        StatusLabel.Text =
          $"Scope control queued for MAIN/SUB: {description}.";
    }

    private bool SendScopeControl(
      IcomScopeControlRequest request,
      string description)
    {
      IcomLanSpectrumSettings settings =
        ctx.Settings.IcomLanSpectrum;

      bool routed =
        ScopeController.RequestControl(
          settings.Source,
          ScopeControlPath(settings),
          request);

      if (routed)
      {
        PendingScopeControls.Track(request, DateTime.UtcNow);
        ScopeReadbackRequestedForSession = false;
      }

      StatusLabel.Text =
        routed
          ? $"Scope control queued via {ScopeController.EffectivePath}: {description}; awaiting radio confirmation."
          : "Scope control could not be queued. Check the selected control path, " +
            "authenticated Direct LAN connection or SkyCAT backend.";

      return routed;
    }

    private void RequestSelectedFixedEdgeReadback()
    {
      if (LocalHold ||
          !CanReadScopeViaSkyCat())
        return;

      IcomScopeFrame? frame =
        ScopeState.LatestSelectedFrame;

      if (frame == null ||
          !frame.Geometry.IsValid)
        return;

      int frequencyRange =
        GetFixedEdgeFrequencyRange(
          frame.Geometry);
      int edgeNumber =
        Math.Clamp(
          ctx.Settings.IcomLanSpectrum
            .ScopeEdgeNumber,
          1,
          (IsIc705Scope ? 3 : 4));

      if (frequencyRange == 0)
      {
        StatusLabel.Text =
          "Cannot read the selected Edge preset because the current raw scope geometry is outside the IC-9700 144/430/1200 MHz ranges.";
        return;
      }

      if (RequestSkyCatFixedEdgeReadback(
            frequencyRange,
            edgeNumber))
      {
        StatusLabel.Text =
          $"Reading IC-9700 fixed Edge {edgeNumber} preset…";
      }
    }

    private void CatControl_IcomFixedEdgeReadbackReceived(
      IcomFixedEdgeReadbackState state)
    {
      if (IsDisposed ||
          Disposing)
        return;

      try
      {
        BeginInvoke(
          (Action)(() =>
          {
            if (IsDisposed)
              return;

            PendingScopeControls.ObserveFixedEdgeReadback(state);
            bool stillPending =
              PendingScopeControls.TryGet(
                0, IcomScopeControlKind.FixedEdge,
                out IcomScopeControlRequest pendingEdge) &&
              pendingEdge.FrequencyRange == state.FrequencyRange &&
              pendingEdge.EdgeNumber == state.EdgeNumber;
            if (stillPending)
            {
              StatusLabel.Text =
                $"Fixed Edge {state.EdgeNumber} readback did not match " +
                "the requested preset; awaiting confirmation.";
              return;
            }

            IcomLanSpectrumSettings settings =
              ctx.Settings.IcomLanSpectrum;

            settings.FixedEdgePresets ??=
              new Dictionary<string, IcomScopeFixedEdgePreset>();

            string key =
              $"{state.FrequencyRange}:{state.EdgeNumber}";

            settings.FixedEdgePresets[key] =
              new IcomScopeFixedEdgePreset
              {
                LowerHz =
                  state.LowerHz,
                UpperHz =
                  state.UpperHz
              };

            ctx.Settings.SaveToFile();

            StatusLabel.Text =
              $"Read IC-9700 Edge {state.EdgeNumber}: " +
              $"{state.LowerHz / 1_000_000.0:0.000}–" +
              $"{state.UpperHz / 1_000_000.0:0.000} MHz.";
          }));
      }
      catch (InvalidOperationException)
      {
        // Panel is closing.
      }
    }


    private void EditSelectedFixedEdge()
    {
      if (LocalHold ||
          !CanSendScopeControl())
        return;

      IcomScopeFrame? frame =
        ScopeState.LatestSelectedFrame;

      if (frame == null ||
          !frame.Geometry.IsValid ||
          (frame.Mode !=
             (byte)IcomScopeMode.Fixed &&
           frame.Mode !=
             (byte)IcomScopeMode.ScrollFixed))
        return;

      int frequencyRange =
        GetFixedEdgeFrequencyRange(
          frame.Geometry);

      if (frequencyRange == 0)
      {
        StatusLabel.Text =
          "Fixed-edge editing is unavailable because the raw IC-9700 scope geometry is outside the 144/430/1200 MHz preset ranges.";
        return;
      }

      IcomLanSpectrumSettings settings =
        ctx.Settings.IcomLanSpectrum;
      int edgeNumber =
        Math.Clamp(
          settings.ScopeEdgeNumber,
          1,
          (IsIc705Scope ? 3 : 4));
      string key =
        $"{frequencyRange}:{edgeNumber}";

      (long minimum,
       long maximum) =
        GetFixedEdgeRangeBounds(
          frequencyRange);

      long lowerHz =
        Math.Clamp(
          RoundToKilohertz(
            frame.Geometry.LowerFrequencyHz),
          minimum,
          maximum -
          1_000);
      long upperHz =
        Math.Clamp(
          RoundToKilohertz(
            frame.Geometry.UpperFrequencyHz),
          lowerHz +
          1_000,
          maximum);

      settings.FixedEdgePresets ??=
        new Dictionary<string, IcomScopeFixedEdgePreset>();

      if (settings.FixedEdgePresets
          .TryGetValue(
            key,
            out IcomScopeFixedEdgePreset? saved) &&
          saved.LowerHz >= minimum &&
          saved.UpperHz <= maximum &&
          saved.UpperHz > saved.LowerHz)
      {
        lowerHz =
          saved.LowerHz;
        upperHz =
          saved.UpperHz;
      }

      using var dialog =
        new IcomScopeFixedEdgeDialog(
          frequencyRange,
          edgeNumber,
          lowerHz,
          upperHz);

      if (dialog.ShowDialog(this) !=
          DialogResult.OK)
        return;

      // Do not save unconfirmed requested radio-register values as though
      // they were installed presets. The matching post-write EDGE readback
      // persists the actual device state on successful confirmation.
      bool routed =
        SendScopeControl(
          IcomScopeControlRequest.ForFixedEdge(
            frequencyRange,
            edgeNumber,
            dialog.LowerHz,
            dialog.UpperHz),
          $"fixed edge {edgeNumber} {dialog.LowerHz / 1_000_000.0:0.000}–{dialog.UpperHz / 1_000_000.0:0.000} MHz");

      if (routed &&
          TryGetControlScope(
            out byte scope))
      {
        SendScopeControl(
          IcomScopeControlRequest.ForEdge(
            scope,
            edgeNumber),
          $"edge {edgeNumber}");
      }
    }

    private int GetFixedEdgeFrequencyRange(
      IcomScopeGeometry geometry)
    {
      if (!geometry.IsValid)
        return 0;

      long center =
        geometry.LowerFrequencyHz +
        geometry.SpanHz / 2;

      if (IsIc705Scope)
      {
        for (int range = 1; range <= 17; range++)
        {
          var bounds = GetFixedEdgeRangeBounds(range);
          if (center >= bounds.Minimum && center <= bounds.Maximum) return range;
        }
        return 0;
      }

      if (center is >=
            144_000_000 and <=
            148_000_000)
        return 1;

      if (center is >=
            430_000_000 and <=
            450_000_000)
        return 2;

      if (center is >=
            1_240_000_000 and <=
            1_300_000_000)
        return 3;

      return 0;
    }

    private (long Minimum, long Maximum) GetFixedEdgeRangeBounds(int frequencyRange)
    {
      if (IsIc705Scope)
      {
        long[] starts = [30_000, 1_600_000, 2_000_000, 6_000_000, 8_000_000, 11_000_000,
          15_000_000, 20_000_000, 22_000_000, 26_000_000, 30_000_000, 45_000_000,
          60_000_000, 74_800_000, 108_000_000, 137_000_000, 400_000_000];
        return (starts[frequencyRange - 1], frequencyRange == 17 ? 470_000_000 : frequencyRange == 16 ? 200_000_000 : starts[frequencyRange]);
      }
      return frequencyRange switch
      {
        1 =>
          (144_000_000,
           148_000_000),
        2 =>
          (430_000_000,
           450_000_000),
        3 =>
          (1_240_000_000,
           1_300_000_000),
        _ =>
          throw new ArgumentOutOfRangeException(
            nameof(frequencyRange))
      };
    }

    private static long RoundToKilohertz(
      long frequencyHz) =>
      checked(
        1_000 *
        (long)Math.Round(
          frequencyHz /
          1_000.0,
          MidpointRounding.AwayFromZero));

    private static double NormalizeReferenceLevel(
      double referenceDb)
    {
      if (!double.IsFinite(
            referenceDb))
        return 0;

      return Math.Clamp(
        Math.Round(
          referenceDb * 2,
          MidpointRounding.AwayFromZero) / 2.0,
        -20.0,
        20.0);
    }

    private static string FormatSpanChoice(
      long spanHz)
    {
      return spanHz >= 1_000_000
        ? $"{spanHz / 1_000_000.0:0.###} MHz"
        : $"{spanHz / 1_000.0:0.###} kHz";
    }

    private readonly IcomScopeForecastWorker scopeForecast = new();

    private void RefreshTuningOverlay()
    {
      RadioLink link =
        ctx.FrequencyControl.RadioLink;

      long receiveHz =
        double.IsFinite(
          link.CorrectedDownlinkFrequency) &&
        link.CorrectedDownlinkFrequency > 0
          ? checked((long)Math.Round(
              link.CorrectedDownlinkFrequency))
          : 0;

      long transmitHz =
        double.IsFinite(
          link.CorrectedUplinkFrequency) &&
        link.CorrectedUplinkFrequency > 0
          ? checked((long)Math.Round(
              link.CorrectedUplinkFrequency))
          : 0;

      Slicer.Mode? receiveMode = null;
      Slicer.Mode? transmitMode = null;

      if (link.TxCust != null)
      {
        if (link.HasDownlink)
          receiveMode =
            link.DownlinkMode;

        if (link.HasUplink)
          transmitMode =
            link.UplinkMode;
      }
      else if (ctx.Slicer != null)
      {
        receiveMode =
          ctx.Slicer.CurrentMode;
      }

      RefreshScopePrediction(link);
      SpectrumView.SetHardwareFilter(ReadHardwareFilter());
      SpectrumView.SetTuningOverlay(
        receiveHz,
        receiveMode,
        transmitHz,
        transmitMode,
        GetScopeDisplayFrequencyOffsetHz(
          0),
        GetScopeDisplayFrequencyOffsetHz(
          1),
        IcomScopeRxPassbandPreferences.FromSettings(
          ctx.Settings.IcomLanSpectrum));
    }

    private long GetScopeDisplayFrequencyOffsetHz(
      byte scope)
    {
      RadioLink link =
        ctx.FrequencyControl.RadioLink;
      TransverterSettings settings =
        ctx.Settings.Transverter;

      if (scope == 1)
      {
        if (!settings.TxCatOffsetEnabled ||
            !double.IsFinite(
              link.CorrectedUplinkFrequency) ||
            link.CorrectedUplinkFrequency <= 0)
          return 0;

        return settings.GetCatLoOffset(
          link.CorrectedUplinkFrequency);
      }

      if (!settings.RxCatOffsetEnabled ||
          !double.IsFinite(
            link.CorrectedDownlinkFrequency) ||
          link.CorrectedDownlinkFrequency <= 0)
        return 0;

      return settings.GetCatLoOffset(
        link.CorrectedDownlinkFrequency);
    }

    private static string FormatHalfSpan(long spanHz)
    {
      if (spanHz <= 0)
        return "Span unknown";

      double half = spanHz / 2.0;

      return half >= 1_000_000
        ? $"±{half / 1_000_000.0:0.###} MHz"
        : $"±{half / 1_000.0:0.###} kHz";
    }

    private static string FormatToolbarFrequency(
      long frequencyHz)
    {
      return frequencyHz > 0
        ? $"{frequencyHz / 1_000_000.0:0.000000} MHz"
        : "—";
    }

    private void Capture_StatusChanged(string message)
    {
      if (IsDisposed || !IsHandleCreated) return;

      try
      {
        BeginInvoke((Action)(() =>
        {
          if (!IsDisposed)
            StatusLabel.Text = message;
        }));
      }
      catch (InvalidOperationException)
      {
        // The panel is closing.
      }
    }

    internal void RefreshLocalizedUi()
    {
      DiagnosticsBtn.Text = UiLocalizationService.Get("Spectrum.Diagnostics");
      if (Capture == null)
      {
        StatusLabel.Text = UiLocalizationService.Get("Spectrum.StoppedHint");
        StatsLabel.Text = UiLocalizationService.Get("Spectrum.NotConnected");
      }
      ScopeTips.SetToolTip(ScopeBandBox, UiLocalizationService.Get("Spectrum.TipScopeBand"));
      ScopeTips.SetToolTip(ScopeModeBox, UiLocalizationService.Get("Spectrum.TipScopeMode"));
      ScopeTips.SetToolTip(SpanEdgeBox, UiLocalizationService.Get("Spectrum.TipSpanEdge"));
      ScopeTips.SetToolTip(ReferenceBox, UiLocalizationService.Get("Spectrum.TipReference"));
      ScopeTips.SetToolTip(SweepSpeedBox, UiLocalizationService.Get("Spectrum.TipSweep"));
      ScopeTips.SetToolTip(VbwBox, UiLocalizationService.Get("Spectrum.TipVbw"));
      ScopeTips.SetToolTip(HoldBtn, UiLocalizationService.Get("Spectrum.TipHold"));
      ScopeTips.SetToolTip(PeakBtn, UiLocalizationService.Get("Spectrum.TipPeak"));
      ScopeTips.SetToolTip(WaterfallBtn, UiLocalizationService.Get("Spectrum.TipWaterfall"));
      ScopeTips.SetToolTip(AverageBox, UiLocalizationService.Get("Spectrum.TipAverage"));
      ScopeTips.SetToolTip(SmoothBox, UiLocalizationService.Get("Spectrum.TipSmooth"));
      ScopeTips.SetToolTip(ZoomBox, UiLocalizationService.Get("Spectrum.TipZoom"));
      ScopeTips.SetToolTip(ReadbackBtn, UiLocalizationService.Get("Spectrum.TipReadback"));
      ScopeTips.SetToolTip(DiagnosticsBtn, UiLocalizationService.Get("Spectrum.TipDiagnostics"));
      if (DiagnosticsBtn.ContextMenuStrip is ContextMenuStrip menu && menu.Items.Count >= 2)
      {
        menu.Items[0].Text = UiLocalizationService.Get("Spectrum.DiagnosticsMenu");
        menu.Items[1].Text = UiLocalizationService.Get("Spectrum.CopyDiagnostics");
      }
    }

    private void RefreshUiStatus()
    {
      IcomLanSpectrumCapture? capture = Capture;
      if (capture == null)
        return;

      CatControlEngine? scopeBackend =
        ctx.CatControl
          .GetIcomScopeControlBackend();
      EnsureIndependentSkyCatControl();
      bool independentReady = SkyCatScopeControl?.IsReady == true;

      if (!ReferenceEquals(
            scopeBackend,
            LastScopeControlBackend) ||
          independentReady != LastIndependentSkyCatReady)
      {
        LastIndependentSkyCatReady = independentReady;
        LastScopeControlBackend =
          scopeBackend;
        ScopeReadbackCompletedForSession =
          false;
        ScopeReadbackRequestedForSession =
          false;
        ScopeReadbackAttempts = 0;
        LastScopeReadbackRequestUtc = DateTime.MinValue;
        LastScopeReadback = null;
        LastScopeReadbackUtc = null;
        PendingEdgeSyncScope = -1;
        PendingScopeControls.Clear();
        UnconfirmedScopeControlCount = 0;
        LastFixedEdgeConfirmationRequestUtc = DateTime.MinValue;
        ScopeController.Reset();
        UpdateScopeControlAvailability();
      }

      if (!LocalHold &&
          !ScopeReadbackCompletedForSession &&
          CanReadScopeViaSkyCat())
      {
        // Do not flood SCOPE_DATA every 500 ms while readback is missing.
        RequestScopeOutputIfDue(force: false);
        RequestInitialScopeReadbackIfNeeded();
      }

      DateTime now = DateTime.UtcNow;
      IcomScopeControlRequest[] unconfirmed =
        PendingScopeControls.Expire(now);
      if (unconfirmed.Length > 0)
      {
        UnconfirmedScopeControlCount += unconfirmed.Length;
        // Do not assume the CAT queue's acceptance implies a hardware
        // write. Restore actual frame geometry and request a fresh register
        // readback after the confirmation deadline.
        ScopeReadbackRequestedForSession = false;
        RequestScopeReadback();
        StatusLabel.Text =
          $"IC-9700 did not confirm {unconfirmed.Length} spectrum setting(s) " +
          "within 20 seconds; displaying actual radio state. Check SkyCAT " +
          "command logs/control path.";
        RefreshScopeGeometryUi();
      }
      IcomLanSpectrumCapture? nativeLan = NativeLanAssistCapture;
      DateTime? nativeLast = nativeLan?.LastScopeFrameUtc;
      bool nativeLanActive =
        nativeLan != null &&
        nativeLast != null &&
        (now - nativeLast.Value).TotalSeconds < 1.0;

      IcomLanSpectrumCapture effectiveCapture =
        nativeLanActive ? nativeLan! : capture;
      long scopeFrames = effectiveCapture.ScopeFrameCount;
      long scopeUpdates = effectiveCapture.ScopeUpdateCount;

      // Status polling is only a fallback; the session router deduplicates
      // the exact frame and never replays it after a clear or source switch.
      if (effectiveCapture.LatestScopeFrame is { } latestFrame)
        QueueScopeRender(latestFrame, Volatile.Read(ref ScopeCaptureEpoch));

      if (nativeLanActive != LastStatsUsedNativeLan)
      {
        LastStatsUsedNativeLan = nativeLanActive;
        LastScopeFrames = scopeFrames;
        LastScopeUpdates = scopeUpdates;
        LastRateTime = now;
        ScopeFps = 0;
        WaveformUpdateFps = 0;
        FreshPaintFps = 0;
        LastFreshPaintCount = SpectrumView.PaintMetrics.FreshPaintCount;
        SpectrumView.PaintMetrics.ResetWindow();
        WaterfallDeliveryFps = 0;
        LastProcessedSweeps = SpectrumView.ProcessedSweeps;
      }

      double elapsed = (now - LastRateTime).TotalSeconds;

      if (elapsed >= 0.4)
      {
        ScopeFps = (scopeFrames - LastScopeFrames) / elapsed;
        WaveformUpdateFps = (scopeUpdates - LastScopeUpdates) / elapsed;
        long freshPaints = SpectrumView.PaintMetrics.FreshPaintCount;
        FreshPaintFps = (freshPaints - LastFreshPaintCount) / elapsed;
        LastFreshPaintCount = freshPaints;
        long processedSweeps = SpectrumView.ProcessedSweeps;
        WaterfallDeliveryFps = (processedSweeps - LastProcessedSweeps) / elapsed;
        LastScopeFrames = scopeFrames;
        LastScopeUpdates = scopeUpdates;
        LastProcessedSweeps = processedSweeps;
        LastRateTime = now;
      }

      string radio =
        capture.IsDirectLan
          ? $"Direct LAN {capture.DetectedRadioAddress ?? ctx.Settings.IcomLanSpectrum.RadioAddress}:" +
            $"{capture.DetectedCivPort?.ToString() ?? "negotiating"}"
          : nativeLanActive
            ? $"LAN {nativeLan!.DetectedRadioAddress ?? "auto"}:" +
              $"{nativeLan.DetectedCivPort?.ToString() ?? "auto"}"
            : capture.IsSkyCatStream
              ? "SkyCAT TCP fallback"
              : capture.DetectedRadioAddress ??
                (string.IsNullOrWhiteSpace(ctx.Settings.IcomLanSpectrum.RadioAddress)
                  ? "auto"
                  : ctx.Settings.IcomLanSpectrum.RadioAddress);

      IcomLanSpectrumSettings spectrumSettings =
        ctx.Settings.IcomLanSpectrum;

      IcomScopeControlPath resolvedControlPath =
        IcomScopeController.ResolveControlPath(
          spectrumSettings.Source,
          ScopeControlPath(spectrumSettings));

      (int Pending, long Dropped, long Rejected)? queueStats =
        ctx.CatControl.GetIcomScopeControlQueueStats();

      if (queueStats?.Pending == 0 &&
          CanReadScopeViaSkyCat() &&
          PendingScopeControls.TryGet(
            0, IcomScopeControlKind.FixedEdge,
            out IcomScopeControlRequest pendingFixedEdge) &&
          now - LastFixedEdgeConfirmationRequestUtc >
            TimeSpan.FromSeconds(4) &&
          RequestSkyCatFixedEdgeReadback(
            pendingFixedEdge.FrequencyRange,
            pendingFixedEdge.EdgeNumber))
      {
        // Query only after the queued write has drained, never on each
        // waveform frame. The reply is checked against the exact preset.
        LastFixedEdgeConfirmationRequestUtc = now;
      }

      if (!LocalHold &&
          ScopeReadbackCompletedForSession &&
          !ScopeReadbackRequestedForSession &&
          queueStats.HasValue &&
          queueStats.Value.Pending == 0 &&
          CanReadScopeViaSkyCat() &&
          RequestSkyCatScopeReadback())
      {
        ScopeReadbackRequestedForSession =
          true;
      }

      var painting = SpectrumView.PaintMetrics.Snapshot();
      var gpuPerf = SpectrumView.GpuPerf;
      var gpuTiming = gpuPerf.Timing;

      string transportSummary =
        capture.IsDirectLan
          ? "Direct LAN"
          : nativeLanActive
            ? "Native LAN"
            : capture.IsSkyCatStream
              ? "SkyCAT TCP"
              : "Passive LAN";

      string health =
        effectiveCapture.InvalidScopeFrameCount > 0
          ? $"Bad scope {effectiveCapture.InvalidScopeFrameCount:N0}"
          : !effectiveCapture.IsSkyCatStream &&
            effectiveCapture.SequenceGapCount > 0
            ? $"Seq skips {effectiveCapture.SequenceGapCount:N0}"
            : "No gaps";

      // Radio-side controls intentionally stay disabled for a passive
      // RS-BA1 read-only session. Show how to enable them safely instead
      // of leaving the operator with unexplained grey controls.
      string controlHint =
        resolvedControlPath == IcomScopeControlPath.ReadOnly
          ? " (Settings: use SkyCAT)"
          : resolvedControlPath == IcomScopeControlPath.SkyCat &&
            scopeBackend == null
            ? " (backend offline)"
            : resolvedControlPath == IcomScopeControlPath.SkyCat &&
              !ScopeReadbackCompletedForSession
              ? ScopeReadbackAttempts >= MaxInitialScopeReadbackAttempts
                ? " (sync failed; manual controls available)"
                : " (waiting sync; manual controls available)"
              : "";

      // The detailed counters, remote address, dropped/rejected CAT writes,
      // sequence skips and 475-point packet format remain in Diagnostics.
      // Day-to-day UI contains only actionable state and live throughput.
      StatsLabel.Text = IcomScopeStatusSummary.Format(
        transportSummary, WaterfallDeliveryFps,
        FormatControlPath(resolvedControlPath),
        resolvedControlPath == IcomScopeControlPath.ReadOnly,
        SkyCatScopeConnectionAvailable,
        ScopeReadbackCompletedForSession,
        PendingScopeControls.Count, unconfirmed.Length);
      if (ScopeReadbackCompletedForSession && LastScopeReadback?.IsPartial == true)
        StatsLabel.Text += $" · PARTIAL {LastScopeReadback.FieldsPresent?.Count ?? 0}/16";
      else if (!ScopeReadbackCompletedForSession &&
               (scopeBackend?.LastIcomScopeReadbackCount ??
                SkyCatScopeControl?.LastReadbackFieldCount) == 0)
        StatsLabel.Text += " · SYNC ERROR (0/16 valid registers)";
      // Diagnostics tooltip updated after the full details are assembled below.

      LastDiagnosticsText =
        string.Join(
          Environment.NewLine,
          "SkyRoof Icom Spectrum Diagnostics",
          $"Data source: {FormatSpectrumSource(spectrumSettings.Source)}",
          $"Direct LAN FAST: {spectrumSettings.DirectLanFastSweep}",
          $"Direct LAN TX radio MOD input: {capture.TxAudioStatus.ModSource}",
          $"Direct LAN TX UDP PCM packets: {capture.TxAudioStatus.UdpSent:N0}",
          $"Direct LAN TX audio level: {capture.TxAudioStatus.LastSentDbfs:F1} dBFS (local PCM, not measured RF)",
          $"Native RX ingress pending: {capture.NativeIngressQueued:N0}",
          $"Native RX ingress dropped: {capture.NativeIngressDrops:N0}",
          $"Native CI-V transport missing: {capture.NativeCivSequenceGaps:N0}",
          $"Native CI-V transport duplicates: {capture.NativeCivDuplicates:N0}",
          $"Native CI-V transport reordered: {capture.NativeCivReordered:N0}",
          $"Transport: {radio}",
          $"Control path: {FormatControlPath(resolvedControlPath)}",
          $"Scope write backend: {(CanSendScopeControl() ? "READY" : "NOT READY")}",
          $"Scope target receiver: {(TryGetControlScope(out byte targetScope) ? (targetScope == 1 ? "SUB" : "MAIN") : "unknown; select MAIN/SUB or wait for CI-V SELECT")}",
          $"MODE enabled: {ScopeModeBox.Enabled}; SPAN/EDGE enabled: {SpanEdgeBox.Enabled}; mode index: {ScopeModeBox.SelectedIndex}",
          $"Scope readback: {(LastScopeReadbackUtc.HasValue ? LastScopeReadbackUtc.Value.ToString("O") : "not completed")}",
          $"SkyCAT scope fields in last survey: {((scopeBackend?.LastIcomScopeReadbackCount ?? SkyCatScopeControl?.LastReadbackFieldCount) is int count && count >= 0 ? $"{count}/16" : "survey pending")}",
          $"SkyCAT scope-only CAT TCP: {(SkyCatScopeControl == null ? "using RX/TX CAT engine" : $"{(independentReady ? "connected" : "offline")} / 127.0.0.1:{SkyCatScopeControl.PortNumber}")}",
          $"SkyCAT scope-only CAT last error: {SkyCatScopeControl?.LastError ?? "none"}",
          $"SkyCAT scope-only CAT rejected writes: {SkyCatScopeControl?.RejectedWriteCount ?? 0}",
          $"Queue pending: {queueStats?.Pending.ToString("N0") ?? "n/a"}",
          $"Queue dropped: {queueStats?.Dropped.ToString("N0") ?? "n/a"}",
          $"Queue rejected: {queueStats?.Rejected.ToString("N0") ?? "n/a"}",
          $"UI metadata coalesced (not waveform loss): {ScopeFrameMailbox.ReplacedFrames:N0}",
          $"UI complete-sweep metadata coalesced: {ScopeFrameMailbox.ReplacedCompleteSweeps:N0}",
          $"Processing queue dropped sweeps: {SpectrumView.ProcessingDroppedSweeps:N0}",
          $"Processing queue dropped partials: {SpectrumView.ProcessingDroppedPartials:N0}",
          $"Scope renderer: {SpectrumView.WaterfallRenderer}",
          $"GPU scope buffer swaps: {SpectrumView.GpuPresentCount:N0}",
          $"GPU geometry presentation swaps: {gpuPerf.PresentFps:0.0}/s (not DWM presentations), interpolated {gpuPerf.InterpolatedCount:N0}",
          $"GPU fresh waveform swaps: {gpuPerf.FreshFps:0.0}/s (not DWM presentations), total {gpuPerf.FreshCount:N0}",
          $"GPU draw+swap wall time p95/p99: {gpuTiming.PaintP95Ms:F1}/{gpuTiming.PaintP99Ms:F1} ms",
          $"GPU fresh swap interval p95/p99/max: {gpuTiming.IntervalP95Ms:F1}/{gpuTiming.IntervalP99Ms:F1}/{gpuTiming.IntervalMaxMs:F1} ms",
          $"GPU last swapped waveform age after assembly: {gpuTiming.LastAgeMs:F1} ms",
          $"Control changes awaiting radio confirmation: {PendingScopeControls.Count}",
          $"Unconfirmed controls after timeout: {UnconfirmedScopeControlCount}",
          $"Packets: {effectiveCapture.PacketCount:N0}",
          $"CI-V frames: {effectiveCapture.CivFrameCount:N0}",
          $"Complete sweeps: {scopeFrames:N0}",
          $"Complete sweeps captured: {ScopeFps:0.0}/s",
          $"Selected complete sweeps processed: {WaterfallDeliveryFps:0.0}/s",
          $"Waveform updates received: {WaveformUpdateFps:0.0}/s",
          $"UI fresh waveform OnPaint completions: {FreshPaintFps:0.0}/s (not DWM presentations)",
          $"Paint CPU wall time p95/p99: {painting.PaintP95Ms:F1}/{painting.PaintP99Ms:F1} ms",
          $"Fresh waveform paint interval p95/p99/max: {painting.IntervalP95Ms:F1}/{painting.IntervalP99Ms:F1}/{painting.IntervalMaxMs:F1} ms",
          $"Last painted waveform age after assembly: {painting.LastAgeMs:F1} ms",
          $"Fresh waveform paint count: {SpectrumView.PaintMetrics.FreshPaintCount:N0}",
          $"Invalid scope frames: {effectiveCapture.InvalidScopeFrameCount:N0}",
          $"Serial transport sequence skips (not proven lost 27 00 sweeps): {effectiveCapture.SequenceGapCount:N0}",
          $"Duplicate chunks: {effectiveCapture.DuplicateChunkCount:N0}",
          $"Sequence resets: {effectiveCapture.SequenceResetCount:N0}",
          $"LAN length overflow packets: {effectiveCapture.LanLengthOverflowPacketCount:N0}");
      ScopeTips.SetToolTip(StatsLabel,
        "双击打开诊断详情。可查看连接端点、完整 CI-V 统计、序列缺口和 CAT 队列。");
      ScopeTips.SetToolTip(StatusLabel, StatusLabel.Text);
      UpdateScopeControlAvailability();

      DateTime? last = effectiveCapture.LastScopeFrameUtc;
      bool scopeStale =
        last == null || (now - last.Value).TotalSeconds > 1.5;

      if (capture.IsRunning && scopeStale)
        RequestScopeOutputIfDue(force: false);

      if (capture.LastError != null)
      {
        StatusLabel.Text = capture.LastError;
      }
      else if (capture.IsRunning &&
               (last == null || (now - last.Value).TotalSeconds > 3))
      {
        StatusLabel.Text =
          capture.IsDirectLan
            ? capture.PacketCount == 0
              ? "Direct LAN authenticated/connecting, but no native CI-V waveform has arrived yet."
              : "Direct LAN CI-V is active, but no complete native 27 00 sweep has been decoded yet."
            : capture.IsSkyCatStream
              ? capture.PacketCount == 0
                ? $"Connected/waiting for SkyCAT scope TCP/{ctx.Settings.IcomLanSpectrum.SkyCatScopePort}; " +
                  (CanUseSkyCatScopeControl()
                    ? "CI-V 27 10 / 27 11 are being reasserted."
                    : "scope output control is read-only.")
                : "SkyCAT scope stream is connected, but no complete CI-V 27 00 sweep has been assembled yet."
              : capture.PacketCount == 0
                ? $"Listening for IC-9700 UDP/{ctx.Settings.IcomLanSpectrum.SerialPort} traffic..."
                : "RS-BA1 LAN traffic detected, but no CI-V 27 00 waveform yet. " +
                  "Toggle the RS-BA1 Spectrum Scope CLOSED/OPEN and compare the passive observation.";
      }
      else if (capture.IsRunning && last != null)
      {
        StatusLabel.Text =
          capture.IsDirectLan
            ? $"Receiving native combined IC-9700 475-bin LAN waveform · {capture.TransportName}."
            : nativeLanActive
              ? $"Receiving high-rate native IC-9700 LAN 27 00 waveform · " +
                $"{nativeLan!.DetectedRadioAddress ?? "radio"}:" +
                $"{nativeLan.DetectedCivPort?.ToString() ?? "auto"} · " +
                (CanUseSkyCatScopeControl()
                  ? "SkyCAT controls scope."
                  : "scope control read-only.")
              : $"Receiving IC-9700 CI-V 27 00 spectrum data · {capture.TransportName}.";
      }
    }

    private void UpdateStatusRow()
    {
      if (SpectrumRootLayout == null) return;
      bool visible = IcomScopeDiagnosticsReport.ShowInline(StatusLabel.Text);
      float height = visible ? 26f * DeviceDpi / 96f : 0f;
      if (SpectrumRootLayout.RowStyles[2].Height == height) return;
      StatusLabel.Visible = visible;
      SpectrumRootLayout.RowStyles[2].Height = height;
    }

    private IcomScopeDiagnosticsReport CreateDiagnosticsReport() =>
      new(StatsLabel.Text, StatusLabel.Text,
         LastDiagnosticsText + Environment.NewLine + SpectrumView.PredictionDiagnostics +
         Environment.NewLine + SpectrumView.FilterDiagnostics, ScopeToolbarDiagnostics());

    private void ShowSpectrumDiagnostics()
    {
      using var dialog = new IcomScopeDiagnosticsDialog(CreateDiagnosticsReport());
      dialog.ShowDialog(this);
    }

    private static string FormatSpectrumSource(
      IcomLanSpectrumSource source) =>
      source switch
      {
        IcomLanSpectrumSource.SkyCat => "SkyCAT",
        IcomLanSpectrumSource.RsBa1 => "RS-BA1",
        IcomLanSpectrumSource.DirectLan => "Direct LAN",
        _ => source.ToString()
      };

    private static string FormatControlPath(
      IcomScopeControlPath path) =>
      path switch
      {
        IcomScopeControlPath.SkyCat => "SkyCAT",
        IcomScopeControlPath.DirectLan => "Direct LAN (experimental)",
        IcomScopeControlPath.ReadOnly => "Read only",
        _ => path.ToString()
      };

    private void RequestScopeOutputIfDue(bool force)
    {
      bool nativeCat = Capture?.ExternalCatPipeName != null;
      if (UsingDirectLanSource && !nativeCat)
        return;

      IcomLanSpectrumSettings settings =
        ctx.Settings.IcomLanSpectrum;

      ScopeController.RequestOutputIfDue(
        settings.Source,
        ScopeControlPath(settings),
        force);
    }

    private void QueueSavedScopeControlsIfWritable()
    {
      if (!CanSendScopeControl())
        return;

      IcomLanSpectrumSettings settings =
        ctx.Settings.IcomLanSpectrum;

      if (!IsIc705Scope && settings.ScopeBand !=
          IcomLanScopeBand.Auto)
      {
        byte selectedScope =
          settings.ScopeBand ==
            IcomLanScopeBand.Sub
            ? (byte)1
            : (byte)0;

        if (ScopeController.RequestControl(
              settings.Source,
              ScopeControlPath(settings),
              IcomScopeControlRequest
                .ForSelectedScope(
                  selectedScope)))
          PendingEdgeSyncScope =
            selectedScope;
      }

      IcomScopeSweepSpeed speed =
        (IcomScopeSweepSpeed)Math.Clamp(
          (int)settings.ScopeSweepSpeed,
          0,
          2);

      // Sweep speed is per receiver. Keep both receivers coherent so changing
      // MAIN/SUB later does not resurrect an old front-panel speed.
      ScopeController.RequestControl(
        settings.Source,
        ScopeControlPath(settings),
        IcomScopeControlRequest.ForSweepSpeed(
          0,
          speed));

      if (!IsIc705Scope)
      ScopeController.RequestControl(
        settings.Source,
        ScopeControlPath(settings),
        IcomScopeControlRequest.ForSweepSpeed(
          1,
          speed));

      IcomScopeVbw vbw =
        (IcomScopeVbw)Math.Clamp(
          (int)settings.ScopeVbw,
          0,
          1);

      if (settings.ManageAdvancedScopeControls)
      {
        ScopeController.RequestControl(
          settings.Source,
          ScopeControlPath(settings),
          IcomScopeControlRequest.ForVbw(
            0,
            vbw));

        if (!IsIc705Scope)
        ScopeController.RequestControl(
          settings.Source,
          ScopeControlPath(settings),
          IcomScopeControlRequest.ForVbw(
            1,
            vbw));

        ScopeController.RequestControl(
          settings.Source,
          ScopeControlPath(settings),
          IcomScopeControlRequest.ForScopeDuringTx(
            settings.ScopeDuringTx));

        ScopeController.RequestControl(
          settings.Source,
          ScopeControlPath(settings),
          IcomScopeControlRequest.ForCenterType(
            settings.ScopeCenterType));

        if (!IsIc705Scope)
        ScopeController.RequestControl(
          settings.Source,
          ScopeControlPath(settings),
          IcomScopeControlRequest.ForMarkerPosition(
            settings.ScopeMarkerPosition));
      }

      double referenceDb =
        NormalizeReferenceLevel(
          settings.ScopeReferenceLevelDb);

      ScopeController.RequestControl(
        settings.Source,
        ScopeControlPath(settings),
        IcomScopeControlRequest
          .ForReferenceLevel(
            0,
            referenceDb));

      if (!IsIc705Scope)
      ScopeController.RequestControl(
        settings.Source,
        ScopeControlPath(settings),
        IcomScopeControlRequest
          .ForReferenceLevel(
            1,
            referenceDb));

      if (!TryGetControlScope(
            out byte scope))
      {
        // AUTO has no selected receiver until the first displayable frame.
        // SPEED/REF are already synchronized globally; defer only the
        // receiver-specific fixed-edge write to whichever scope appears first.
        PendingEdgeSyncScope = -2;
        return;
      }

      IcomScopeFrame? frame =
        ScopeState.LatestSelectedFrame;

      if (frame?.Mode is
            (byte)IcomScopeMode.Fixed or
            (byte)IcomScopeMode.ScrollFixed)
      {
        ScopeController.RequestControl(
          settings.Source,
          ScopeControlPath(settings),
          IcomScopeControlRequest.ForEdge(
            scope,
            Math.Clamp(
              settings.ScopeEdgeNumber,
              1,
              (IsIc705Scope ? 3 : 4))));
        PendingEdgeSyncScope = -1;
      }
      else if (frame == null)
      {
        PendingEdgeSyncScope = scope;
      }

    }

    internal void ApplyDisplaySettings()
    {
      LoadSettingsToUi();
    }

    internal void ApplyControlSettings()
    {
      ScopeReadbackRequestedForSession =
        false;

      // HOLD is an atomic display snapshot. Remember an explicit Settings edit
      // and apply it only after the snapshot is released.
      if (LocalHold)
      {
        PendingControlSettingsApply =
          true;
        return;
      }

      LoadSettingsToUi();

      if (Capture == null)
        return;

      if (CanUseSkyCatScopeControl() &&
          CanReadScopeViaSkyCat() &&
          !ScopeReadbackCompletedForSession)
      {
        // The operator explicitly changed Settings before initialization
        // finished. Read the radio first, then apply those deliberate edits.
        PendingControlSettingsApply =
          true;
        RequestInitialScopeReadbackIfNeeded();
        StatusLabel.Text =
          "Waiting for the initial IC-9700 scope readback before applying spectrum-control changes.";
        return;
      }

      QueueSavedScopeControlsIfWritable();
    }

    internal void ApplySettings()
    {
      // Changing transport/source is a new acquisition session, so a stale
      // display HOLD must not survive the restart.
      if (LocalHold)
      {
        LocalHold = false;
        FrameRouter.SetHold(false);
        SpectrumView.SetHold(false);
        UpdateDisplayButtons();
      }

      bool restart = Capture != null;
      bool retainedAudio = ctx.DirectLanMediaOwner?.IsActive == true;
      if (restart)
        StopCapture(terminateDirectLanMedia: true);
      else if (retainedAudio)
        ctx.DirectLanMediaOwner?.Stop();

      LoadSettingsToUi();

      if (restart)
        StartCapture();
      else if (retainedAudio && UsingDirectLanSource &&
               (IcomDirectLanMediaOwner.NativeCatRequested(ctx.Settings) ||
                IcomDirectLanMediaOwner.PreserveAudioOnScopeStop(
                  IcomLanSpectrumSource.DirectLan, ctx.Settings.IcomDirectLan)))
        ctx.DirectLanMediaOwner?.GetOrStart();
    }

    private void IcomLanSpectrumPanel_FormClosing(object? sender, FormClosingEventArgs e)
    {
      moreScopeDialog?.Close();
      ctx.CatControl.IcomScopeReadbackReceived -=
        CatControl_IcomScopeReadbackReceived;
      ctx.CatControl.IcomFixedEdgeReadbackReceived -=
        CatControl_IcomFixedEdgeReadbackReceived;
      ctx.CatControl.IcomMeterReadbackReceived -=
        CatControl_IcomMeterReadbackReceived;
      UiTimer.Stop();
      StopCapture();

      ctx.IcomLanSpectrumPanel = null;
      ctx.Presentation.SetPanelOpen(DesktopPanel.IcomLanSpectrum, false);
    }
  }
}
