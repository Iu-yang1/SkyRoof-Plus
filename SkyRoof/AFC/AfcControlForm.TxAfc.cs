using System.Drawing;
using System.Windows.Forms;

namespace SkyRoof.AFC;

public sealed partial class AfcControlForm
{
    private readonly TabPage echoPage = new("TX AFC");
    private readonly TableLayoutPanel echoLayout = new();
    private readonly Label echoSummary = new();
    private readonly Label echoStatus = new();
    private readonly Label echoInput = new();
    private readonly Label echoCwTitle = new();
    private readonly Label echoManualTitle = new();
    private readonly Label echoCwHint = new();
    private readonly Label[] echoCaptions = { new(), new(), new() };
    private readonly Label[] echoValues = { new(), new(), new() };
    private readonly Button echoStart = new();
    private string? displayedTarget, displayedGroup;
    private long? displayedCalibration;
    private bool? displayedAutoEcho;
    private readonly Button armEcho = new() { AutoSize = true };
    private readonly Button sendSignal = new();
    private readonly Button stopSignal = new();
    private Guid? cwKeyId;
    private CancellationTokenSource? cwKeyCancellation;
    private bool cwKeyPending, cwStopPending;
    private double cwKeyLoHz, cwResidualHz;
    private string? cwKeyError;
    private SkyRoof.CW.CwTransmitController? cwKeyController;
    private bool CwSignalBusy => cwKeyPending || cwStopPending ||
        (cwKeyId is Guid id && cwKeyController?.IsCalibrationSending(id) == true);
    private readonly Button applyEcho = new() { AutoSize = true };
    private readonly Button clearEcho = new() { AutoSize = true };
    private readonly TextBox echoGroup = new() { Width = 180 };
    private readonly Button saveGroup = new() { AutoSize = true };
    private readonly NumericUpDown manualEcho = new() { Minimum = long.MinValue, Maximum = long.MaxValue, Width = 125 };
    private readonly Button saveEcho = new() { AutoSize = true };
    private FrequencyWidget.EchoReference? cwReference;
    private DateTime cwArmedUtc, cwKeyedUtc;
    private AfcObservation? cwCandidate;
    private double? preKeyTone;
    private bool cwKeySeen;
    private bool CwEchoArmed => cwReference != null;

    internal void SelectEchoPage(bool tx) => tabs.SelectedTab = tx ? echoPage : tabs.TabPages[0];

    // Reparent the existing visual block, never duplicate capture or FFT.
    private void MoveSharedSpectrum()
    {
        var destination = tabs.SelectedTab == echoPage ? echoLayout :
            tabs.SelectedIndex == 0 ? trackingLayout : null;
        if (destination == null || spectrumBlock.Parent == destination) return;
        spectrumBlock.Parent?.Controls.Remove(spectrumBlock);
        destination.Controls.Add(spectrumBlock, 0, 1);
        spectrum.SetTargetInteraction(active && (destination != echoLayout || CwEchoArmed));
    }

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

    private void ArmCwEcho()
    {
        if (CwEchoArmed) { CancelCwEcho(); RefreshEchoPage(); return; }
        if (!owner.TxEchoAvailable || owner.IsAfcTransmitting || CwSignalBusy) return;
        cwKeyId = null;
        cwKeyError = null;
        if (!active)
        {
            if (!owner.RxAfcChecked) ctx.Settings.Afc.Control = AfcControlMode.Assist;
            if (!Start()) return;
        }
        var cfg = ctx.Settings.Afc;
        int axis = AfcDirectionResolver.Resolve(cfg.RfIfSign, owner.RadioLink.DownlinkMode);
        cwReference = owner.CreateEchoReference(-1, "", cfg.DesiredOffsetHz, axis);
        if (cwReference == null) return;
        owner.CwEchoMeasuring = true;
        cwArmedUtc = DateTime.UtcNow;
        currentMode = AfcSignalMode.CW;
        input.UpdateTarget(currentMode, true, cfg.TargetOffsetHz, preserveLegacyTone: true);
        spectrum.SetMeasurement(null, cwReference!.ExpectedHz);
        RefreshEchoPage();
    }

    private async Task SendCwSignalAsync()
    {
        if (!CwEchoArmed || cwKeyId != null || CwSignalBusy || owner.IsAfcTransmitting ||
            owner.RadioLink.UplinkMode != Slicer.Mode.CW || ctx.CwTransmit is not { } controller)
            return;
        if (!owner.TryGetEchoCatTxHz(out long catHz, out cwKeyLoHz))
        {
            cwKeyError = T("上行 CAT 未连接或频率映射不可用。", "TX CAT disconnected or frequency mapping unavailable.");
            RefreshEchoPage();
            return;
        }

        Guid id = Guid.NewGuid();
        cwKeyId = id;
        cwKeyController = controller;
        cwKeyCancellation = new CancellationTokenSource();
        CancellationToken token = cwKeyCancellation.Token;
        cwKeyPending = true;
        cwKeyError = null;
        cwCandidate = null;
        cwKeySeen = false;
        cwArmedUtc = DateTime.UtcNow;
        RefreshEchoPage();
        try
        {
            await controller.SendCalibrationAsync(id, catHz, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The scoped STOP path owns cleanup.
            Serilog.Log.Debug("TX AFC CW send cancelled");
        }
        catch (Exception ex)
        {
            cwKeyError = ex.Message;
            Serilog.Log.Warning(ex, "TX AFC CI-V CW send failed");
        }
        finally
        {
            cwKeyPending = false;
            if (!IsDisposed && !Disposing) RefreshEchoPage();
        }
    }

    private async Task StopCwSignalAsync()
    {
        if (cwStopPending || cwKeyId is not Guid id || cwKeyController is not { } controller)
            return;
        cwStopPending = true;
        cwKeyCancellation?.Cancel();
        try
        {
            await controller.StopCalibrationAsync(id);
        }
        catch (Exception ex)
        {
            cwKeyError = ex.Message;
            Serilog.Log.Warning(ex, "TX AFC CI-V CW STOP failed");
        }
        finally
        {
            cwKeyCancellation?.Dispose();
            cwKeyCancellation = null;
            cwStopPending = false;
            if (!IsDisposed && !Disposing) RefreshEchoPage();
        }
    }

    private bool SelectCwEchoTarget(double hz)
    {
        if (!CwEchoArmed) return false;
        cwCandidate = null;
        preKeyTone = null;
        input.UpdateTarget(AfcSignalMode.CW, true, hz, preserveLegacyTone: true);
        spectrum.SetMeasurement(null, cwReference!.ExpectedHz);
        return true;
    }

    private bool ObserveCwEcho(AfcObservation observation)
    {
        if (cwReference is not { } reference) return false;
        if (observation.SampleUtc < cwArmedUtc) return true;
        if (!owner.IsAfcTransmitting)
        {
            if (!cwKeySeen && observation.HasAbsoluteReference) preKeyTone = observation.IfOffsetHz;
            return true;
        }
        if (cwKeyId is Guid id && cwKeyController?.GetCalibrationTxHz(id) == null) return true;
        if (!cwKeySeen)
        {
            cwKeySeen = true;
            cwKeyedUtc = DateTime.UtcNow;
        }
        // Reject samples buffered before the actual PTT transition. The
        // selected tone is operator-identified; no autonomous peak hopping.
        if (observation.SampleUtc < cwKeyedUtc || !observation.HasAbsoluteReference ||
            observation.Ambiguous || observation.Confidence < .6 || observation.SigmaHz > 20 ||
            (preKeyTone is double old && Math.Abs(old - observation.IfOffsetHz) < 15)) return true;
        double residual = observation.IfOffsetHz - reference.ExpectedHz;
        if (cwKeyId is Guid keyId)
        {
            if (cwKeyController?.GetCalibrationTxHz(keyId) is not long actualHz) return true;
            residual = owner.FixedCwResidual(reference, observation.SampleUtc,
                actualHz + cwKeyLoHz, observation.IfOffsetHz);
        }
        if (!double.IsFinite(residual)) return true;
        cwResidualHz = residual;
        cwCandidate = observation;
        spectrum.SetMeasurement(observation.IfOffsetHz, reference.ExpectedHz);
        return true;
    }

    private void ApplyCwEcho()
    {
        if (cwReference is not { } reference || cwCandidate == null ||
            owner.IsAfcTransmitting || CwSignalBusy || cwKeyError != null) return;
        CancelCwEcho();
        bool applied = owner.QueueEchoCorrection(reference, cwResidualHz);
        echoStatus.Text = applied ? T("已提交单次校准", "One-shot calibration submitted")
            : T("无需修正或参考已改变，请重新测量", "No correction needed or reference changed; measure again");
    }

    private void CancelCwEcho()
    {
        if (!CwEchoArmed) return;
        bool mustStop = CwSignalBusy;
        cwReference = null;
        cwCandidate = null;
        preKeyTone = null;
        cwKeySeen = false;
        owner.CwEchoMeasuring = false;
        currentMode = owner.CurrentAfcMode;
        if (active) input.UpdateTarget(currentMode, ctx.Settings.Afc.SsbPilotEnabled,
            AfcSpectrumReference.AnalysisOffset(ctx.Settings.Afc, currentMode));
        spectrum.SetMeasurement(null, AfcSpectrumReference.DisplayMarker(ctx.Settings.Afc, currentMode));
        echoStatus.Text = "";
        if (mustStop) _ = StopCwSignalAsync();
        else
        {
            cwKeyCancellation?.Dispose();
            cwKeyCancellation = null;
        }
    }

    private void RefreshEchoPage()
    {
        bool available = owner.TxEchoAvailable;
        bool transmitting = owner.IsAfcTransmitting;
        echoInput.Text = input.IsRunning ? T("● IF 采集中", "● IF capture running") : T("○ IF 未连接", "○ IF disconnected");
        echoInput.ForeColor = input.IsRunning ? palette.Good : palette.Muted;
        echoStart.Text = active ? T("停止 IF", "STOP IF") : T("启动 IF", "START IF");
        echoValues[0].Text = available ? $"{owner.RadioLink.BaseUplinkFrequency:N0} Hz" : "—";
        echoValues[1].Text = available ? $"{owner.RadioLink.EchoCalibrationHz:+0;-0;0} Hz" : "—";
        var target = available ? owner.RadioLink.TxCust : null;
        string? group = target?.CalibrationGroupId;
        bool targetChanged = displayedTarget != target?.uuid;
        if (targetChanged || (!manualEcho.Focused && displayedCalibration != target?.EchoCalibrationHz))
        {
            displayedCalibration = target?.EchoCalibrationHz;
            manualEcho.Value = displayedCalibration ?? 0;
        }
        if (targetChanged || (!echoGroup.Focused && displayedGroup != group))
        {
            displayedGroup = group;
            int separator = group?.IndexOf(':') ?? -1;
            echoGroup.Text = group == null ? "" : group[(separator + 1)..];
        }
        if (targetChanged || displayedAutoEcho != owner.TxEchoEnabled) echoStatus.Text = "";
        displayedTarget = target?.uuid;
        displayedAutoEcho = owner.TxEchoEnabled;

        if (cwReference is { } armed && (!owner.IsEchoReferenceCurrent(armed) ||
            (CwSignalBusy && (!input.IsRunning || !available))))
        {
            CancelCwEcho();
            echoStatus.Text = T("校准参考已改变，请重新测量。", "Calibration reference changed; arm again.");
        }
        if (cwKeyId is Guid keyId && cwKeyController?.GetCalibrationError(keyId) is { } keyError)
            cwKeyError = keyError;
        if (CwEchoArmed && !CwSignalBusy && cwKeyId == null &&
            DateTime.UtcNow - cwArmedUtc > TimeSpan.FromMinutes(2))
        {
            CancelCwEcho();
            echoStatus.Text = T("测量已超时，可重新开始。", "Measurement timed out; arm again.");
        }
        echoValues[2].Text = CwEchoArmed && cwCandidate != null
            ? $"{cwResidualHz:+0.0;-0.0;0.0} Hz" : "—";
        if (CwEchoArmed)
        {
            if (cwCandidate is { } observation)
                echoStatus.Text = T($"回波已测得 · IF {observation.IfOffsetHz:+0.0;-0.0;0.0} Hz · σ {observation.SigmaHz:F1} Hz · 质量 {observation.Confidence:P0}。{(transmitting ? "结束发射后应用。" : "确认回波后应用。")}",
                    $"Echo measured · IF {observation.IfOffsetHz:+0.0;-0.0;0.0} Hz · σ {observation.SigmaHz:F1} Hz · quality {observation.Confidence:P0}. {(transmitting ? "Release PTT to apply." : "Confirm and apply.")}");
            else
                echoStatus.Text = transmitting
                    ? T("正在发射：点选自己的 CW 回波，等待有效测量。", "Transmitting: select your own CW echo and wait for a valid measurement.")
                    : cwKeyPending ? T("正在请求 CI-V 键控。", "Requesting CI-V keying.")
                    : CwSignalBusy ? T("循环 CW 测试中：点选回波，测量完成后停止发送。", "CW test repeating: select echo, then stop TX.")
                    : cwKeyId != null ? T("测试已结束；无有效回波时请取消并重新测量。", "Test ended; cancel and re-arm if no valid echo.")
                    : T("确认频率空闲后发送测试，也可使用物理电键。", "Confirm a clear frequency, then send test or use a physical key.");
        }
        else if (!available) echoStatus.Text = T("请选择线性转发器。", "Select a linear transponder.");
        else if (string.IsNullOrEmpty(echoStatus.Text))
            echoStatus.Text = owner.TxEchoEnabled
                ? T("FT4 自动回波校准已启用；也可手动进行 CW 单次校准。", "FT4 own-echo calibration enabled; manual CW calibration is also available.")
                : T("可手动进行 CW 校准；TX AFC 复选框控制 FT4 自动更新。", "Manual CW calibration is available; the TX AFC checkbox controls automatic FT4 updates.");
        if (cwKeyError != null) echoStatus.Text = cwKeyError;
        if (cwStopPending) echoStatus.Text = T("正在停止 CI-V 键控。", "Stopping CI-V keyer.");
        armEcho.Text = CwEchoArmed ? T("取消校准", "Cancel") : T("准备测量", "Arm CW");
        armEcho.BackColor = CwEchoArmed ? palette.Surface : palette.Accent;
        armEcho.ForeColor = CwEchoArmed ? palette.Text : palette.SelectedText;
        armEcho.Enabled = CwEchoArmed || (available && !transmitting && !CwSignalBusy);
        sendSignal.Enabled = CwEchoArmed && cwKeyId == null && !CwSignalBusy && !transmitting &&
            owner.RadioLink.UplinkMode == Slicer.Mode.CW && ctx.CwTransmit is { State.Sending: false };
        stopSignal.Enabled = CwSignalBusy && !cwStopPending;
        sendSignal.BackColor = sendSignal.Enabled ? palette.Accent : palette.Surface;
        sendSignal.ForeColor = sendSignal.Enabled ? palette.SelectedText : palette.Text;
        stopSignal.ForeColor = stopSignal.Enabled ? palette.Warning : palette.Muted;
        applyEcho.Enabled = CwEchoArmed && cwCandidate != null && !transmitting && !CwSignalBusy && cwKeyError == null;
        applyEcho.BackColor = applyEcho.Enabled ? palette.Accent : palette.Surface;
        applyEcho.ForeColor = applyEcho.Enabled ? palette.SelectedText : palette.Text;
        clearEcho.Enabled = saveEcho.Enabled = saveGroup.Enabled = available && !transmitting && !CwSignalBusy;
        manualEcho.Enabled = echoGroup.Enabled = available;
    }
}
