using System;
using System.Drawing;
using System.Windows.Forms;

namespace SkyRoof.AFC
{
  public sealed partial class AfcControlForm
  {
    private void BuildTabStyle()
    {
      tabs.Dock = DockStyle.Fill;
      tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
      tabs.ItemSize = new Size(110, 29);
      tabs.SizeMode = TabSizeMode.Fixed;
      tabs.DrawItem += (_, e) =>
      {
        var page = tabs.TabPages[e.Index];
        bool selected = e.Index == tabs.SelectedIndex;
        using var bg = new SolidBrush(selected ? palette.Surface : palette.Background);
        using var fg = new SolidBrush(selected ? palette.Accent : palette.Muted);
        e.Graphics.FillRectangle(bg, e.Bounds);
        TextRenderer.DrawText(e.Graphics, page.Text, Font, e.Bounds,
          selected ? palette.Accent : palette.Muted,
          TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (selected)
          using (var line = new Pen(palette.Accent, 2))
            e.Graphics.DrawLine(line, e.Bounds.Left + 3,
              e.Bounds.Bottom - 2, e.Bounds.Right - 3, e.Bounds.Bottom - 2);
      };

    }

    private void BuildHeader(TableLayoutPanel layout)
    {
      var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
      header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156));
      header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
      heading.Dock = DockStyle.Fill;
      heading.Font = new Font("Segoe UI Semibold", 13, FontStyle.Bold);
      heading.TextAlign = ContentAlignment.MiddleLeft;
      heading.ForeColor = palette.Text;
      inputStatus.Dock = DockStyle.Fill;
      inputStatus.TextAlign = ContentAlignment.MiddleRight;
      inputStatus.ForeColor = palette.Muted;
      startButton.Text = "启动 IF";
      StyleButton(startButton);
      header.Controls.Add(heading, 0, 0);
      header.Controls.Add(inputStatus, 1, 0);
      header.Controls.Add(startButton, 2, 0);
      layout.Controls.Add(header, 0, 0);

    }

    private TableLayoutPanel BuildSpectrumBlock(TableLayoutPanel layout)
    {
      var spectrumBlock = new TableLayoutPanel
      {
        Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
        Margin = new Padding(0, 3, 0, 10)
      };
      spectrumBlock.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
      spectrumBlock.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
      var spectrumToolbar = new FlowLayoutPanel
      {
        Dock = DockStyle.Fill, WrapContents = false, AutoScroll = false,
        BackColor = palette.Surface, Padding = new Padding(4, 3, 3, 1)
      };
      Label toolbarLabel(string caption) => new()
      {
        Text = caption, AutoSize = true, ForeColor = palette.Muted,
        Margin = new Padding(6, 7, 1, 0)
      };
      spanBox.DropDownStyle = ComboBoxStyle.DropDownList;
      spanBox.Width = 85;
      spanBox.Items.AddRange(new object[] { "12 kHz", "6 kHz", "2 kHz", "1 kHz" });
      spanBox.SelectedIndex = 0;
      averageBox.DropDownStyle = ComboBoxStyle.DropDownList;
      averageBox.Width = 82;
      averageBox.Items.AddRange(new object[] { "OFF", "100 ms", "200 ms", "400 ms" });
      averageBox.SelectedIndex = 2;
      foreach (ComboBox combo in new[] { spanBox, averageBox })
      {
        combo.BackColor = palette.Plot;
        combo.ForeColor = palette.Text;
        combo.FlatStyle = FlatStyle.Flat;
        combo.Margin = new Padding(1, 2, 4, 1);
      }
      waterfallCheck.Text = "WF";
      waterfallCheck.Checked = true;
      peakCheck.Text = "PEAK";
      haloCheck.Text = "HALO";
      bhCheck.Text = "BH4";
      bhCheck.Checked = true;
      foreach (CheckBox option in new[]
        { waterfallCheck, peakCheck, haloCheck, bhCheck })
      {
        option.AutoSize = true;
        option.ForeColor = palette.Text;
        option.Margin = new Padding(6, 6, 1, 0);
      }
      spectrumToolbar.Controls.Add(toolbarLabel("SPAN"));
      spectrumToolbar.Controls.Add(spanBox);
      spectrumToolbar.Controls.Add(toolbarLabel("AVG"));
      spectrumToolbar.Controls.Add(averageBox);
      spectrumToolbar.Controls.Add(peakCheck);
      spectrumToolbar.Controls.Add(waterfallCheck);
      spectrumToolbar.Controls.Add(haloCheck);
      spectrumToolbar.Controls.Add(bhCheck);
      spectrum.Dock = DockStyle.Fill;
      spectrum.Margin = new Padding(0, 2, 0, 0);
      spectrum.ApplyPalette(palette);
      spectrum.SetReferenceLevel(ctx.Settings.Afc.SpectrumRefLevelDb);
      spectrum.TargetSelected += OnSpectrumTargetSelected;
      spectrum.ReferenceResetRequested += OnSpectrumReferenceResetRequested;
      spectrum.SpanChanged += OnSpanChanged;
      spectrumBlock.Controls.Add(spectrumToolbar, 0, 0);
      spectrumBlock.Controls.Add(spectrum, 0, 1);
      layout.Controls.Add(spectrumBlock, 0, 1);

      return spectrumBlock;
    }

    private void BuildMetrics(TableLayoutPanel layout)
    {
      var metricRow = new TableLayoutPanel
      {
        Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
        Margin = new Padding(0, 1, 0, 9)
      };
      string[] titles = { "多普勒预测", "残余频偏", "AFC 修正" };
      string[] hints = { "卫星下行预测值", "当前测量目标残差", "当前 RX 修正量" };
      for (int i = 0; i < 3; i++)
      {
        metricRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        var card = metricCards[i];
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(i == 0 ? 0 : 4, 0,
          i == 2 ? 0 : 4, 0);
        card.Padding = new Padding(12, 6, 8, 5);
        card.BackColor = palette.Surface;
        var tile = new TableLayoutPanel
          { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        tile.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        tile.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
        tile.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        metricCaptions[i].Text = titles[i];
        metricCaptions[i].Dock = DockStyle.Fill;
        metricCaptions[i].ForeColor = palette.Muted;
        metrics[i].Dock = DockStyle.Fill;
        metrics[i].Font = new Font("Segoe UI Semibold", 14, FontStyle.Bold);
        metrics[i].ForeColor = palette.Accent;
        var help = metricHelp[i];
        help.Text = hints[i];
        help.Dock = DockStyle.Fill;
        help.ForeColor = palette.Muted;
        tile.Controls.Add(metricCaptions[i], 0, 0);
        tile.Controls.Add(metrics[i], 0, 1);
        tile.Controls.Add(help, 0, 2);
        card.Controls.Add(tile);
        metricRow.Controls.Add(card, i, 0);
      }
      layout.Controls.Add(metricRow, 0, 2);

    }

    private void BuildControls(TableLayoutPanel layout)
    {
      var controls = new TableLayoutPanel
      {
        Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
        Margin = new Padding(0, 0, 0, 10)
      };
      controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
      controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
      var levels = new TableLayoutPanel
      {
        Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
        Padding = new Padding(10, 7, 10, 5),
        Margin = new Padding(0, 0, 5, 0), BackColor = palette.Surface
      };
      levels.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
      levels.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
      levels.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
      var levelTitle = levelCaption;
      levelTitle.Text = "AFC 控制等级";
      levelTitle.Dock = DockStyle.Fill;
      levelTitle.ForeColor = palette.Text;
      levelTitle.Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold);
      var segmented = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
      for (int i = 0; i < 3; i++)
        segmented.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
      offButton.Text = "关闭";
      assistButton.Text = "辅助";
      autoButton.Text = "自动";
      foreach (var button in new[] { offButton, assistButton, autoButton })
      {
        StyleButton(button);
        segmented.Controls.Add(button);
      }
      controlHint.Dock = DockStyle.Fill;
      controlHint.ForeColor = palette.Muted;
      levels.Controls.Add(levelTitle, 0, 0);
      levels.Controls.Add(segmented, 0, 1);
      levels.Controls.Add(controlHint, 0, 2);

      var locks = new TableLayoutPanel
      {
        Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
        Padding = new Padding(7, 16, 7, 16),
        BackColor = palette.Surface
      };
      locks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
      locks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
      lockButton.Text = "锁定当前";
      centerButton.Text = "居中并锁定";
      StyleButton(lockButton);
      StyleButton(centerButton);
      locks.Controls.Add(lockButton, 0, 0);
      locks.Controls.Add(centerButton, 1, 0);
      controls.Controls.Add(levels, 0, 0);
      controls.Controls.Add(locks, 1, 0);
      layout.Controls.Add(controls, 0, 3);

    }

    private void BuildDiagnostics(TableLayoutPanel layout)
    {
      var diagnostics = new TableLayoutPanel
      {
        Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
        Padding = new Padding(10, 7, 10, 5),
        BackColor = palette.Surface
      };
      diagnostics.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
      diagnostics.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
      stateLabel.Dock = DockStyle.Fill;
      stateLabel.Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);
      stateDetail.Dock = DockStyle.Fill;
      stateDetail.ForeColor = palette.Muted;
      diagnostics.Controls.Add(stateLabel, 0, 0);
      diagnostics.Controls.Add(stateDetail, 0, 1);
      layout.Controls.Add(diagnostics, 0, 4);
    }

    private void BindControlEvents()
    {
      startButton.Click += (_, _) => { if (active) Stop(); else Start(); };
      offButton.Click += (_, _) => SwitchControl(AfcControlMode.Off);
      assistButton.Click += (_, _) => SwitchControl(AfcControlMode.Assist);
      autoButton.Click += (_, _) => SwitchControl(AfcControlMode.Auto);
      lockButton.Click += (_, _) =>
      {
        AbortPolarityCalibration();
        owner.AfcController.LockHere();
      };
      centerButton.Click += (_, _) =>
      {
        AbortPolarityCalibration();
        owner.AfcController.CenterOn(ctx.Settings.Afc.DesiredOffsetHz);
      };
      owner.AfcTargetInvalidated += OnTargetInvalidated;
      input.ObservationAvailable += OnObservation;
      input.DisplayFrameAvailable += OnDisplayFrame;
      spanBox.SelectedIndexChanged += (_, _) =>
        spectrum.SetSpan(spanBox.SelectedIndex switch
        {
          0 => 12000, 1 => 6000, 2 => 2000, _ => 1000
        });
      averageBox.SelectedIndexChanged += (_, _) => ConfigureDisplay();
      haloCheck.CheckedChanged += (_, _) => ConfigureDisplay();
      bhCheck.CheckedChanged += (_, _) => ConfigureDisplay();
      waterfallCheck.CheckedChanged += (_, _) =>
        spectrum.SetWaterfallVisible(waterfallCheck.Checked);
      peakCheck.CheckedChanged += (_, _) =>
        spectrum.SetPeakHold(peakCheck.Checked);
      VisibleChanged += (_, _) => input.DisplayEnabled = Visible && active;
    }

  }
}
