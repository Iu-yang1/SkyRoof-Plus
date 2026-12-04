namespace SkyRoof.AFC;

public sealed partial class AfcControlForm
{
    private readonly TabPage echoPage = new("TX AFC");
    private readonly Label echoSummary = new() { AutoSize = true };
    private readonly Label echoStatus = new() { AutoSize = true };
    private readonly Button armEcho = new() { AutoSize = true };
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

    private void AddTxEchoPage()
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16) };
        panel.Controls.Add(echoSummary);
        panel.Controls.Add(echoStatus);
        panel.Controls.Add(armEcho);
        panel.Controls.Add(applyEcho);
        panel.Controls.Add(manualEcho);
        panel.Controls.Add(saveEcho);
        panel.Controls.Add(clearEcho);
        panel.Controls.Add(echoGroup);
        panel.Controls.Add(saveGroup);
        echoPage.Controls.Add(panel);
        tabs.TabPages.Add(echoPage);
        armEcho.Click += (_, _) => ArmCwEcho();
        applyEcho.Click += (_, _) => ApplyCwEcho();
        clearEcho.Click += (_, _) => owner.SetEchoCalibration(0);
        saveEcho.Click += (_, _) => owner.SetEchoCalibration((long)manualEcho.Value);
        saveGroup.Click += (_, _) => owner.SetEchoCalibrationGroup(echoGroup.Text);
        echoGroup.PlaceholderText = "Calibration group / 校准组";
    }

    private void RefreshEchoLanguage()
    {
        armEcho.Text = T("开始 / 取消 CW 单次校准", "Arm / cancel one-shot CW calibration");
        applyEcho.Text = T("应用 CW 回波校准", "Apply CW echo calibration");
        clearEcho.Text = T("清除回波校准", "Clear echo calibration");
        saveGroup.Text = T("保存校准组（空 = 独立）", "Save calibration group (empty = independent)");
        saveEcho.Text = T("保存手动校准 Hz", "Save manual calibration Hz");
    }

    private void ArmCwEcho()
    {
        if (CwEchoArmed) { CancelCwEcho(); return; }
        if (!owner.TxEchoAvailable || owner.IsAfcTransmitting) return;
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
        input.UpdateTarget(currentMode, true, cfg.TargetOffsetHz);
        tabs.SelectedTab = tabs.TabPages[0];
        echoStatus.Text = T("在空闲频率手动发送单音；在 IF 频谱选择自身回波。", "Manually transmit a tone on a clear frequency; select its echo in IF spectrum.");
    }

    private bool SelectCwEchoTarget(double hz)
    {
        if (!CwEchoArmed) return false;
        cwCandidate = null;
        preKeyTone = null;
        input.UpdateTarget(AfcSignalMode.CW, true, hz);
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
        cwCandidate = observation;
        spectrum.SetMeasurement(observation.IfOffsetHz, reference.ExpectedHz);
        return true;
    }

    private void ApplyCwEcho()
    {
        if (cwReference is not { } reference || cwCandidate is not { } candidate ||
            owner.IsAfcTransmitting) return;
        CancelCwEcho();
        bool applied = owner.QueueEchoCorrection(reference, candidate.IfOffsetHz - reference.ExpectedHz);
        echoStatus.Text = applied ? T("已提交单次校准", "One-shot calibration submitted")
            : T("无需修正或参考已改变，请重新测量", "No correction needed or reference changed; measure again");
    }

    private void CancelCwEcho()
    {
        if (!CwEchoArmed) return;
        cwReference = null;
        cwCandidate = null;
        preKeyTone = null;
        cwKeySeen = false;
        owner.CwEchoMeasuring = false;
        currentMode = owner.CurrentAfcMode;
        if (active) input.UpdateTarget(currentMode, ctx.Settings.Afc.SsbPilotEnabled,
            AfcSpectrumReference.AnalysisOffset(ctx.Settings.Afc, currentMode));
    }

    private void RefreshEchoPage()
    {
        echoSummary.Text = owner.TxEchoAvailable
            ? $"TX base: {owner.RadioLink.BaseUplinkFrequency:N0} Hz · AFC {owner.RadioLink.EchoCalibrationHz:+0;-0;0} Hz"
            : T("请选择线性转发器", "Select a linear transponder");
        if (cwReference is { } reference)
        {
            if (DateTime.UtcNow - cwArmedUtc > TimeSpan.FromMinutes(2)) CancelCwEcho();
            else if (cwKeySeen && !owner.IsAfcTransmitting && cwCandidate != null)
            {
                tabs.SelectedTab = echoPage;
                echoStatus.Text = $"CW residual: {cwCandidate.Value.IfOffsetHz - cwReference!.ExpectedHz:+0.0;-0.0;0.0} Hz";
            }
        }
        armEcho.Enabled = owner.TxEchoAvailable;
        applyEcho.Enabled = CwEchoArmed && cwCandidate != null && !owner.IsAfcTransmitting;
        clearEcho.Enabled = saveEcho.Enabled = saveGroup.Enabled = owner.TxEchoAvailable && !owner.IsAfcTransmitting;
    }
}
