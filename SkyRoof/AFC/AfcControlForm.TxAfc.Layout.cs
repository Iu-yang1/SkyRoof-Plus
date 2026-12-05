using System.Drawing;
using System.Windows.Forms;

namespace SkyRoof.AFC;

public sealed partial class AfcControlForm
{
    private TableLayoutPanel EchoPanel(int columns, int rows) => new()
    {
        Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows,
        Margin = new Padding(3), Padding = new Padding(8, 5, 8, 5),
        BackColor = palette.Surface
    };

    private void StyleEchoLabel(Label label, bool emphasis = false)
    {
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.ForeColor = emphasis ? palette.Text : palette.Muted;
        if (emphasis) label.Font = new Font("Segoe UI Semibold", 11, FontStyle.Bold);
    }

    private void AddTxEchoPage()
    {
        echoPage.BackColor = palette.Background;
        echoPage.ForeColor = palette.Text;
        echoLayout.Dock = DockStyle.Fill;
        echoLayout.Padding = new Padding(12);
        echoLayout.BackColor = palette.Background;
        echoLayout.ColumnCount = 1;
        echoLayout.RowCount = 5;
        echoLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in new[] { 44, 0, 88, 158, 58 })
            echoLayout.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        StyleEchoLabel(echoSummary, true);
        StyleEchoLabel(echoInput);
        echoInput.TextAlign = ContentAlignment.MiddleRight;
        StyleButton(echoStart);
        header.Controls.Add(echoSummary, 0, 0);
        header.Controls.Add(echoInput, 1, 0);
        header.Controls.Add(echoStart, 2, 0);
        echoLayout.Controls.Add(header, 0, 0);

        BuildEchoMetrics();
        BuildEchoControls();
        var status = EchoPanel(1, 1);
        StyleEchoLabel(echoStatus);
        status.Controls.Add(echoStatus, 0, 0);
        echoLayout.Controls.Add(status, 0, 4);
        echoPage.Controls.Add(echoLayout);
        tabs.TabPages.Insert(1, echoPage);
        echoStart.Click += (_, _) =>
        {
            if (active) Stop();
            else
            {
                if (!owner.RxAfcChecked) ctx.Settings.Afc.Control = AfcControlMode.Assist;
                Start();
            }
        };
        armEcho.Click += (_, _) => ArmCwEcho();
        sendSignal.Click += async (_, _) => await SendCwSignalAsync();
        stopSignal.Click += async (_, _) => await StopCwSignalAsync();
        applyEcho.Click += (_, _) => ApplyCwEcho();
        clearEcho.Click += (_, _) => { CancelCwEcho(); owner.SetEchoCalibration(0); };
        saveEcho.Click += (_, _) => { CancelCwEcho(); owner.SetEchoCalibration((long)manualEcho.Value); };
        saveGroup.Click += (_, _) => { CancelCwEcho(); owner.SetEchoCalibrationGroup(echoGroup.Text); };
    }

    private void RefreshEchoLanguage()
    {
        echoSummary.Text = T("上行回波校准", "Uplink echo calibration");
        echoCaptions[0].Text = T("校准后上行基准", "Corrected TX base");
        echoCaptions[1].Text = T("已保存 TX AFC", "Saved TX AFC");
        echoCaptions[2].Text = T("CW 回波残差", "CW echo residual");
        echoCwTitle.Text = T("CW 单次校准", "One-shot CW");
        echoCwHint.Text = T("ICOM CI-V · 手动停止", "ICOM CI-V · manual stop");
        sendSignal.Text = T("发送测试", "Send test");
        stopSignal.Text = T("停止发送", "Stop TX");
        echoManualTitle.Text = T("手动校准 (Hz) / 共享组", "Manual (Hz) / group");
        applyEcho.Text = T("应用回波", "Apply echo");
        clearEcho.Text = T("清零", "Clear");
        saveGroup.Text = T("保存组", "Save group");
        saveEcho.Text = T("保存", "Save");
        echoGroup.PlaceholderText = T("校准组（空 = 独立）", "Group (empty = independent)");
    }

    private void BuildEchoMetrics()
    {
        var metricsRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        for (int i = 0; i < echoValues.Length; i++)
        {
            metricsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
            var tile = EchoPanel(1, 2);
            tile.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tile.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
            tile.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
            StyleEchoLabel(echoCaptions[i]);
            echoCaptions[i].Margin = Padding.Empty;
            echoCaptions[i].TextAlign = ContentAlignment.MiddleLeft;
            StyleEchoLabel(echoValues[i]);
            echoValues[i].AutoSize = false;
            echoValues[i].Margin = Padding.Empty;
            echoValues[i].Font = new Font("Segoe UI Semibold", 16, FontStyle.Regular);
            echoValues[i].TextAlign = ContentAlignment.MiddleLeft;
            echoValues[i].ForeColor = palette.Accent;
            tile.Controls.Add(echoCaptions[i], 0, 0);
            tile.Controls.Add(echoValues[i], 0, 1);
            metricsRow.Controls.Add(tile, i, 0);
        }
        echoLayout.Controls.Add(metricsRow, 0, 2);

    }

    private void BuildEchoControls()
    {
        var controls = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        var cw = EchoPanel(2, 4);
        cw.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cw.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cw.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        cw.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        cw.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        cw.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        StyleEchoLabel(echoCwTitle, true);
        StyleEchoLabel(echoCwHint);
        cw.Controls.Add(echoCwTitle, 0, 0);
        cw.SetColumnSpan(echoCwTitle, 2);
        cw.Controls.Add(echoCwHint, 0, 3);
        cw.SetColumnSpan(echoCwHint, 2);
        foreach (var button in new[] { armEcho, sendSignal, stopSignal, applyEcho, saveEcho, clearEcho, saveGroup })
        {
            button.AutoSize = false;
            StyleButton(button);
        }
        cw.Controls.Add(armEcho, 0, 1);
        cw.Controls.Add(sendSignal, 1, 1);
        cw.Controls.Add(stopSignal, 0, 2);
        cw.Controls.Add(applyEcho, 1, 2);

        var settings = EchoPanel(3, 3);
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27));
        settings.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        settings.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        settings.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        StyleEchoLabel(echoManualTitle, true);
        settings.Controls.Add(echoManualTitle, 0, 0);
        settings.SetColumnSpan(echoManualTitle, 3);
        manualEcho.Dock = DockStyle.Fill;
        manualEcho.BackColor = palette.Plot;
        manualEcho.ForeColor = palette.Text;
        manualEcho.ThousandsSeparator = true;
        echoGroup.Dock = DockStyle.Fill;
        echoGroup.BackColor = palette.Plot;
        echoGroup.ForeColor = palette.Text;
        settings.Controls.Add(manualEcho, 0, 1);
        settings.Controls.Add(saveEcho, 1, 1);
        settings.Controls.Add(clearEcho, 2, 1);
        settings.Controls.Add(echoGroup, 0, 2);
        settings.SetColumnSpan(echoGroup, 2);
        settings.Controls.Add(saveGroup, 2, 2);
        controls.Controls.Add(cw, 0, 0);
        controls.Controls.Add(settings, 1, 0);
        echoLayout.Controls.Add(controls, 0, 3);

    }

}
