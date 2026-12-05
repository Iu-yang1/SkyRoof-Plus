using System;
using System.Drawing;
using System.Windows.Forms;

namespace SkyRoof.AFC
{
  public sealed partial class AfcControlForm
  {
    private static string StateText(AfcLockState state) => state switch
    {
      AfcLockState.Off => T("关闭", "Off"),
      AfcLockState.Acquiring => T("捕获中", "Acquiring"),
      AfcLockState.Locked => T("已锁定", "Locked"),
      AfcLockState.Coasting => T("短时保持", "Coasting"),
      AfcLockState.Hold => T("保持", "Hold"),
      AfcLockState.Lost => T("信号丢失", "Signal lost"),
      AfcLockState.Fault => T("故障", "Fault"),
      _ => state.ToString()
    };

    private static string DetailText(string value) => value switch
    {
      "Control level changed; reacquiring target" => T("控制等级已切换，重新捕获目标", "Control level changed; reacquiring target"),
      "Awaiting fresh IF signal" => T("等待新 IF 信号", "Awaiting fresh IF signal"),
      "Locking currently observed IF frequency" => T("正在锁定当前 IF 频率", "Locking currently observed IF frequency"),
      "Centering selected IF signal" => T("正在将所选 IF 信号移至中心", "Centering selected IF signal"),
      "AFC disabled" => T("AFC 已关闭", "AFC disabled"),
      "SSB relative drift assistance only; no absolute carrier" => T("SSB 仅提供相对漂移辅助，缺少绝对载波参考", "SSB relative drift assistance only; no absolute carrier"),
      "Signal ambiguous, weak, or reference absent; holding" => T("信号不明确、过弱或缺少参考，暂时保持", "Signal ambiguous, weak, or reference absent; holding"),
      "Acquiring selected carrier" => T("正在捕获所选载波", "Acquiring selected carrier"),
      "AFC divergence detected; automatic CAT writes stopped" => T("检测到 AFC 发散，已停止自动 CAT 写频", "AFC divergence detected; automatic CAT writes stopped"),
      "Short signal gap: bounded residual prediction" => T("短暂信号间隙，正在限时预测频偏", "Short signal gap: bounded residual prediction"),
      "AFC divergent: bounded rollback and reacquiring" => T("AFC 发散：撤回部分修正并重新捕获", "AFC divergence: bounded rollback and reacquisition"),
      "AFC divergent: verified sign reversed, backtracking" => T("AFC 发散：确认频率方向反转并回退", "AFC divergence: verified polarity reversal and rollback"),
      "Manual RF/IF sign conflicts with AFC readback; backtracking" => T("手动 RF/IF 方向与读回矛盾，正在回退", "Manual RF/IF polarity conflicts with readback: rolling back"),
      "Manual RF/IF sign requires review" => T("手动 RF/IF 方向需要检查", "Review manually configured RF/IF direction"),
      "Manual RF/IF polarity conflict: releasing correction" => T("RF/IF 方向冲突：正在释放旧修正", "RF/IF polarity conflict: releasing stale correction"),
      "Divergence recovery: verifying new IF" => T("发散恢复：验证后续 IF 观测", "Divergence recovery: checking fresh IF"),
      "No carrier: reverted to orbital Doppler prediction" => T("载波消失，已恢复轨道多普勒预测", "Carrier lost: orbital Doppler only"),
      "No carrier: releasing stale AFC correction toward Doppler" => T("载波消失，正在平滑释放 AFC 旧修正", "Carrier lost: releasing stale AFC offset"),
      "Weak FM carrier: temporal consistency verified" => T("弱 FM 载波：连续短窗频偏一致，已确认", "Weak FM carrier: temporal consistency verified"),
      "No carrier: holding last verified AFC bias; Doppler still running" => T("信号丢失：保持最后可信 AFC 修正，轨道多普勒继续", "Signal lost: holding verified AFC bias, orbital Doppler continues"),
      "No carrier: optional gentle residual release after 30s" => T("无信号超过30秒：按用户设置缓慢释放修正", "No carrier >30 s: optional gentle release"),
      "PTT active: AFC frozen" => T("正在发射，AFC 已冻结", "PTT active: AFC frozen"),
      "Learning IF/CAT polarity from observed tuning" => T("正在根据 CAT 调谐学习 IF 频率方向", "Learning IF/CAT polarity from observed tuning"),
      "Tracking reference" => T("正在跟踪参考信号", "Tracking reference"),
      "IF input stale; automatic tuning stopped" => T("IF 数据已过期，自动调谐已停止", "IF input stale; automatic tuning stopped"),
      "No fresh IF measurement; holding correction" => T("暂无新的 IF 测量，保持当前修正", "No fresh IF measurement; holding correction"),
      "Manual tune: AFC target rebased" => T("检测到手动调谐，已重新定位 AFC 目标", "Manual tune: AFC target rebased"),
      _ => value
    };

    private void RefreshDisplay()
    {
      RefreshLanguage();
      RefreshEchoPage();
      owner.AfcController.Tick(DateTime.UtcNow, owner.IsAfcTransmitting || CwEchoArmed);
      var watchdog = owner.AfcController.Snapshot;
      if (active && !CwEchoArmed && currentMode is AfcSignalMode.CW or AfcSignalMode.FM or AfcSignalMode.SSB)
      {
        DateTime now = DateTime.UtcNow;
        double cat=owner.GetAfcReadbackAt(now),model=owner.GetAfcModelRfAt(now);
        int sign=watchdog.MappingSign;
        if(sign==0)sign=ctx.Settings.Afc.RfIfSign is 1 or -1?ctx.Settings.Afc.RfIfSign:
          AfcDirectionResolver.Resolve(0,owner.CurrentIfAfRadioMode);
        if(owner.AfcCatTimeline.TryReadbackAt(now,out _,out DateTime readUtc))
        {
          double modelAtRead=owner.GetAfcModelRfAt(readUtc);
          double coordinateRate=sign*owner.PredictedRxCatRateHzPerSecond;
          double predictionRate=coordinateRate+sign*watchdog.ResidualRateHzPerSecond;
          double predictedNow=owner.AfcController.PredictIfAt(now,cat,model);
          double predictedAtRead=predictedNow-predictionRate*(now-readUtc).TotalSeconds;
          input.SetTrackingHint(predictedAtRead,owner.AfcController.ReceiverIfCoordinate(cat,modelAtRead,sign),
            readUtc,coordinateRate,predictionRate);
        }
      }
      RefreshSoftwareIfTuning();
      if (active && watchdog.State != lastLoggedLockState)
      {
        Serilog.Log.Information(
          "AFC watchdog: mode={Mode} state={State} rxCorrectionHz={Hz:F1} " +
          "predictedIfHz={IfHz:F1} detail={Detail}",
          currentMode, watchdog.State, watchdog.CorrectionHz,
          watchdog.ObservedIfOffsetHz, watchdog.Detail);
        lastLoggedLockState = watchdog.State;
      }
      // Apply a controlled release of stale AFC residual even if no more
      // IF callbacks arrive after squelch. RX CAT remains single-owner.
      owner.ApplyAfcRxCorrection();
      // Probe-free AFC: no temporary CAT calibration offsets or waiting.
      owner.SetAfcCalibrationOffsetHz(0, false);
      var cfg = ctx.Settings.Afc;
      spectrum.SetReferenceLevel(cfg.SpectrumRefLevelDb);
      if (!ReferenceEquals(settingsGrid.SelectedObject, cfg))
        settingsGrid.SelectedObject = cfg;
      AfcSignalMode mode = CwEchoArmed ? AfcSignalMode.CW : owner.CurrentAfcMode;
      if (active && mode != currentMode)
      {
        currentMode = mode;
        input.UpdateTarget(mode, cfg.SsbPilotEnabled,
          AfcSpectrumReference.AnalysisOffset(cfg, mode));
        spectrum.ClearHistory();
        owner.AfcController.Reset("Radio mode changed");
        if (!AutoAllowed && cfg.Control == AfcControlMode.Auto)
        {
          cfg.Control = AfcControlMode.Assist;
          owner.UpdateRxAfcCheckbox(false);
          ctx.Settings.SaveToFile();
        }
        owner.AfcController.Configure(mode, EffectiveControl());
      }
      // CAT/disconnected receiver can change without changing the signal
      // mode. Do not leave the strip checked when Auto can no longer run.
      if (active && !CwEchoArmed && cfg.Control == AfcControlMode.Auto && !AutoAllowed)
      {
        cfg.Control = AfcControlMode.Assist;
        owner.AfcController.Configure(currentMode, AfcControlMode.Assist);
        owner.UpdateRxAfcCheckbox(false);
        ctx.Settings.SaveToFile();
        if (!Visible) { Stop(); Close(); return; }
      }
      UpdateMeasurementDisplay(cfg);
      UpdateStateDetail(cfg);
      UpdateControlDisplay(cfg);
    }

    private void RefreshSoftwareIfTuning()
    {
      if(ctx.IfAf is { } hub)
      {
        DateTime epoch=DateTime.UtcNow;
        var tuning=active&&input.UsesSharedIf&&ctx.Settings.Afc.SoftwareIfCorrectionEnabled&&!CwEchoArmed
          ?owner.AfcController.SoftwareIfTuningAt(epoch,owner.GetAfcReadbackAt(epoch),
             owner.GetAfcModelRfAt(epoch),owner.PredictedRxCatRateHzPerSecond,owner.IsAfcTransmitting)
          :null;
        hub.SetAfcSoftwareTuning(tuning);
      }
    }

    private void UpdateMeasurementDisplay(AfcSettings cfg)
    {
      var s = owner.AfcController.Snapshot;
      bool freshCat = double.IsFinite(owner.GetAfcReadbackAt(DateTime.UtcNow));
      bool hasCat = owner.TryGetAfcLatestReadbackAge(out double catAge);
      string catZh = freshCat ? "读回有效" :
        hasCat ? $"读回过期 {catAge:F1}s" : "等待读回";
      string catEn = freshCat ? "readback OK" :
        hasCat ? $"stale readback {catAge:F1}s" : "awaiting readback";
      heading.Text = $"{currentMode}  ·  IC-9700 / 12 kHz IF";
      inputStatus.Text = input.IsRunning
        ? double.IsFinite(inputRms) && inputRms > 0
          ? $"● IF RMS {20 * Math.Log10(inputRms):F0} dBFS"
          : T("● IF 采集已启动", "● IF capture running")
        : T("○ IF 未连接", "○ IF disconnected");
      inputStatus.ForeColor = input.IsRunning ? palette.Good : palette.Muted;
      var pipeline = input.Diagnostics;
      AfcObservation latest = pipeline.LastObservation.GetValueOrDefault();
      bool validLatestReference = pipeline.LastObservation.HasValue &&
        latest.Generation == input.Generation && latest.Mode == currentMode &&
        (latest.HasAbsoluteReference || (cfg.SsbRelativeEnabled && latest.HasRelativeReference)) && !latest.Ambiguous &&
        (latest.Confidence >= .6 ||
          (currentMode == AfcSignalMode.FM &&
           latest.Confidence >= .22 && latest.SigmaHz <= 45 &&
           s.State == AfcLockState.Locked));
      bool measured = validLatestReference &&
        s.LastObservationUtc != default &&
        (s.State is AfcLockState.Acquiring or AfcLockState.Locked or AfcLockState.Coasting or AfcLockState.Hold);
      metrics[0].Text = $"{owner.PredictedDownlinkDopplerHz:+0;-0;0} Hz";
      AfcObservation candidate = pipeline.LastObservation.GetValueOrDefault();
      bool freshCandidate = pipeline.LastObservation.HasValue &&
        candidate.Mode == currentMode &&
        candidate.Generation == input.Generation &&
        (DateTime.UtcNow - candidate.SampleUtc).TotalSeconds < 4 &&
        double.IsFinite(candidate.IfOffsetHz) &&
        double.IsFinite(candidate.SigmaHz) && candidate.Confidence > .05;
      // Expose the raw measured FM IF offset when confidence prevents lock.
      // This is a diagnostic only, not a residual eligible for CAT AFC.
      metrics[1].Text = measured ? $"{s.ErrorHz:+0.0;-0.0;0} Hz" :
        freshCandidate ? T($"候选 {candidate.IfOffsetHz:+0;-0;0} Hz",
          $"Candidate {candidate.IfOffsetHz:+0;-0;0} Hz") :
        T("未测量", "No fix");
      metrics[2].Text = $"{s.CorrectionHz:+0.0;-0.0;0} Hz";
      metrics[1].ForeColor = measured && s.State == AfcLockState.Locked
        ? palette.Good : palette.Warning;
      var (measureZh,measureEn)=MeasurementText(cfg,s,pipeline,latest,measured);
      stateLabel.Text = active
        ? T(
            $"状态: {StateText(s.State)}   ·   置信度 {s.Confidence:P0}   ·   CAT {catZh}   ·   {measureZh}",
            $"State: {StateText(s.State)}  ·  Confidence {s.Confidence:P0}  ·  CAT {catEn}  ·  {measureEn}")
        : T("状态: 关闭  ·  IF 输入尚未启动", "State: Off  ·  IF input not started");
      stateLabel.ForeColor = active &&
        s.State == AfcLockState.Locked ? palette.Good : palette.Warning;
    }

    private (string Zh,string En) MeasurementText(AfcSettings cfg,AfcSnapshot s,
      AfcIfInput.PipelineStatus pipeline,AfcObservation latest,bool measured)
    {
      string measureZh, measureEn;
      bool weakVerifiedFm = measured && currentMode == AfcSignalMode.FM &&
        latest.Confidence < .6 && s.State == AfcLockState.Locked;
      if (weakVerifiedFm)
      {
        measureZh = $"弱 FM 已时序确认：{latest.IfOffsetHz:+0;-0;0} Hz · σ {latest.SigmaHz:F0} Hz · 单窗质量 {latest.Confidence:P0}";
        measureEn = $"Weak FM temporally verified: {latest.IfOffsetHz:+0;-0;0} Hz · σ {latest.SigmaHz:F0} Hz · individual quality {latest.Confidence:P0}";
      }
      else if (pipeline.Completed == 0)
      {
        int needed = AfcTrackingProfile.For(currentMode, cfg.SsbPilotEnabled,
          cfg.AcquisitionPreset).MinimumSamples;
        measureZh = pipeline.BufferedSamples < needed
          ? $"等待 IF PCM {pipeline.BufferedSamples}/{needed}"
          : pipeline.Scheduled == 0
            ? "PCM 已到达，等待测量调度"
            : pipeline.Failed > 0
              ? $"测量任务失败 {pipeline.Failed} 次，请检查日志"
              : $"频率测量处理中，已提交 {pipeline.Scheduled} 次";
        measureEn = pipeline.BufferedSamples < needed
          ? $"IF PCM buffer {pipeline.BufferedSamples}/{needed}"
          : pipeline.Scheduled == 0
            ? "PCM ready, waiting for measurement"
            : pipeline.Failed > 0
              ? $"Measurement worker failed {pipeline.Failed} times (see log)"
              : $"Frequency analysis processing; scheduled {pipeline.Scheduled}";
      }
      else if (pipeline.LastObservation is { } raw && !measured)
      {
        // A rejected estimate is not 0 Hz. Report its numerical candidate
        // for diagnostics, but never let it drive the automatic CAT writer.
        measureZh = $"IF 候选 {raw.IfOffsetHz:+0;-0;0} Hz · σ {raw.SigmaHz:F0} Hz · 质量 {raw.Confidence:P0}（未验证）";
        measureEn = $"Unverified IF {raw.IfOffsetHz:+0;-0;0} Hz · σ {raw.SigmaHz:F0} Hz · quality {raw.Confidence:P0}";
      }
      else
      {
        measureZh = $"IF 已测量 {pipeline.Completed} 次";
        measureEn = $"IF measurements {pipeline.Completed}";
      }
      return (measureZh,measureEn);
    }

    private void UpdateStateDetail(AfcSettings cfg)
    {
      var s = owner.AfcController.Snapshot;
      string calibrationZh = cfg.RfIfSign is 1 or -1
        ? "手动 RF/IF 映射" : "RF/IF 自动验证与有界回退";
      string calibrationEn = cfg.RfIfSign is 1 or -1
        ? "Manual RF/IF mapping" : "Automatic IF polarity / bounded recovery";
      string searchZh = currentMode == AfcSignalMode.FM
        ? cfg.FmReferenceCandidateHz is double fm && double.IsFinite(fm)
          ? $"FM 候选 {fm:+0;-0;0} Hz" : "FM 自动搜索"
        : $"搜索 {cfg.TargetOffsetHz:+0;-0;0} Hz";
      string searchEn = currentMode == AfcSignalMode.FM
        ? cfg.FmReferenceCandidateHz is double fmEn && double.IsFinite(fmEn)
          ? $"FM candidate {fmEn:+0;-0;0} Hz" : "FM free search"
        : $"Search {cfg.TargetOffsetHz:+0;-0;0} Hz";
      stateDetail.Text = active
        ? T(
            $"{DetailText(s.Detail)}  ·  {searchZh}  ·  居中 {cfg.DesiredOffsetHz:+0;-0;0} Hz  ·  RF/IF 方向 {(s.MappingSign == 0 ? "待确认" : s.MappingSign.ToString("+0;-0"))}" +
              $"  ·  {calibrationZh}  ·  底噪 {noiseFloorDb:F0} dBFS  ·  削波 {clipFraction:P1}",
            $"{DetailText(s.Detail)}  ·  {searchEn}  ·  Center {cfg.DesiredOffsetHz:+0;-0;0} Hz  ·  RF/IF sign {(s.MappingSign == 0 ? "unknown" : s.MappingSign.ToString("+0;-0"))}" +
              $"  ·  {calibrationEn}  ·  Noise {noiseFloorDb:F0} dBFS  ·  Clipping {clipFraction:P1}")
        : T("请在「高级设置」配置真正的 12 kHz IF 输入，再启动 IF 采集。",
            "Select a real 12 kHz IF input under Advanced settings, then start capture.");
    }

    private void UpdateControlDisplay(AfcSettings cfg)
    {
      startButton.Text = active ? T("停止 IF", "STOP IF") : T("启动 IF", "START IF");
      bool canLock = active && currentMode != AfcSignalMode.FM;
      lockButton.Enabled = canLock;
      centerButton.Enabled = canLock && (currentMode != AfcSignalMode.SSB || cfg.SsbPilotEnabled);
      spectrum.SetTargetInteraction(active && (tabs.SelectedTab != echoPage || CwEchoArmed));
      offButton.Enabled = assistButton.Enabled = active;
      autoButton.Enabled = active && AutoAllowed;
      AfcControlMode level = active ? EffectiveControl() : AfcControlMode.Off;
      foreach (Button b in new[] { offButton, assistButton, autoButton })
      {
        bool selected = b == offButton && level == AfcControlMode.Off ||
          b == assistButton && level == AfcControlMode.Assist ||
          b == autoButton && level == AfcControlMode.Auto;
        b.BackColor = selected ? palette.Accent : palette.Surface;
        b.ForeColor = selected ? palette.SelectedText : palette.Text;
      }
      controlHint.Text = level switch
      {
        AfcControlMode.Auto => T("自动修正仅作用于 RX；PTT 时冻结", "Automatic RX correction, frozen during PTT"),
        AfcControlMode.Assist => T("仅监测 / 不进行 AFC 自动写频", "Monitor only; no automatic CAT tuning"),
        _ => T("已关闭 AFC 自动控制", "Automatic AFC control disabled")
      };
    }

  }
}
