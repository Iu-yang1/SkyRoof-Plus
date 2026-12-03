namespace SkyRoof
{
  public sealed partial class IcomLanSpectrumPanel
  {
    private IcomScopeMoreDialog? moreScopeDialog;
    private Form ScopeDialogOwner => MoreScopeControlsBtn.TopLevelControl as Form ?? ctx.Presentation.Owner;
    private static string T(string zh,string en) => SettingsLanguage.Text(zh,en);

    private void ShowScopeSettings(Form owner)
    {
      using var settings = new SettingsDialog(ctx, "SkyRoof.Settings.IcomLanSpectrum");
      settings.ShowDialog(owner);
    }

    private void ShowMoreScopeControlsDialog()
    {
      if (IsDisposed || Disposing || !MoreScopeControlsBtn.IsHandleCreated) return;
      if (moreScopeDialog is { IsDisposed: false } existing)
      {
        existing.Activate();
        return;
      }

      Form owner = ScopeDialogOwner;
      using var dialog = new IcomScopeMoreDialog();
      moreScopeDialog = dialog;
      DialogResult result;
      try
      {
        PopulateMoreDisplay(dialog);
        PopulateMoreCamera(dialog);
        PopulateMoreHistory(dialog);
        dialog.AddSection(T("电台与高级设置", "Radio and advanced settings"));
        dialog.AddToolbarChoice(T("频谱接收机", "Scope band"), ScopeBandBox);
        dialog.AddAction(T("从电台同步频谱设置", "Read back scope settings"),
          () => RequestScopeReadback(restart: true), ReadbackBtn.Enabled);
        dialog.AddAction(T("完整频谱设置（REF / SPEED / VBW 等）…", "Full spectrum settings (REF / SPEED / VBW)…"),
          () => dialog.DialogResult = DialogResult.Retry);
        result = dialog.ShowCentered(owner);
      }
      finally { moreScopeDialog = null; }
      if (result == DialogResult.Retry && !IsDisposed && !owner.IsDisposed)
        ShowScopeSettings(owner);
    }

    private void PopulateMoreDisplay(IcomScopeMoreDialog dialog)
    {
      dialog.AddSection(T("显示设置", "Display settings"));
      dialog.AddToolbarChoice(T("显示模式", "Display mode"), DisplayModeBox);
      dialog.AddToolbarChoice(T("平均次数 AVG", "Averaging AVG"), AverageBox);
      dialog.AddToolbarChoice(T("平滑 SMOOTH", "Smoothing SMOOTH"), SmoothBox);
      dialog.AddToolbarChoice(T("频率缩放 ZOOM", "Frequency zoom"), ZoomBox);
      dialog.AddToggle(T("峰值保持 PEAK", "Peak hold"), PeakHold, value =>
      {
        PeakHold = value;
        SpectrumView.SetPeakHold(value);
        UpdateDisplayButtons();
      });
      dialog.AddToggle(T("显示瀑布 WF", "Show waterfall"), ctx.Settings.IcomLanSpectrum.ShowWaterfall, value =>
      {
        ctx.Settings.IcomLanSpectrum.ShowWaterfall = value;
        SpectrumView.SetWaterfallVisible(value);
        ctx.Settings.SaveToFile();
        UpdateDisplayButtons();
      });
      dialog.AddAction(T("清除频谱", "Clear spectrum"), () =>
      {
        FrameRouter.Clear(ClearScopeDisplay);
        RefreshScopeGeometryUi();
      });
      dialog.AddAction(T("IC-9700 配色", "IC-9700 palette"), () =>
      {
        var settings = ctx.Settings.IcomLanSpectrum;
        settings.WaterfallPalette = IcomScopeWaterfallPalette.Icom;
        SpectrumView.SetWaterfallDisplay(settings.WaterfallBrightness,settings.WaterfallContrast,settings.WaterfallPalette);
        ctx.Settings.SaveToFile();
      });
    }

    private void PopulateMoreCamera(IcomScopeMoreDialog dialog)
    {
      dialog.AddSection(T("三维频谱", "3D spectrum"));
      dialog.AddCameraEditor(SpectrumView.Camera3D, value => SpectrumView.SetCamera3D(value,true));
      dialog.AddNumber(T("等频率切片不透明度 (%)", "Frequency slice opacity (%)"),
        ctx.Settings.IcomLanSpectrum.SurfaceSliceOpacityPercent, (0,100), value =>
        {
          ctx.Settings.IcomLanSpectrum.SurfaceSliceOpacityPercent = value;
          SpectrumView.SetSliceOpacity(value);
          ctx.Settings.SaveToFile();
        });
      dialog.AddNote(T("默认 12% 不透明度（88% 透明）。青 RX / 红 TX / 绿 RIT / 黄 XIT；前缘外为 Orekit 逐历元 +10 秒预测。",
        "Default 12% opacity (88% transparency). Cyan RX / red TX / green RIT / gold XIT; forward strip: +10 s Orekit epoch forecast."));
    }

    private void PopulateMoreHistory(IcomScopeMoreDialog dialog)
    {
      dialog.AddSection(T("历史回看", "History review"));
      dialog.AddAction(T("冻结观察（继续采集）", "Freeze view (keep capture)"), () =>
      {
        if (!SpectrumView.ReviewFrozen) SpectrumView.SetReviewFrozen(true);
      });
      dialog.AddAction(T("后退 10 秒", "Back 10 s"), () => SpectrumView.SeekReview(-10));
      dialog.AddAction(T("前进 10 秒", "Forward 10 s"), () => SpectrumView.SeekReview(10));
      dialog.AddAction(T("后退 60 秒", "Back 60 s"), () => SpectrumView.SeekReview(-60));
      dialog.AddAction(T("返回实时频谱", "Return to live"), () => SpectrumView.SetReviewFrozen(false));
    }
  }
}
