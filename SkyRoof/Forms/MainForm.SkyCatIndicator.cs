namespace SkyRoof;

public partial class MainForm
{
    private readonly ToolStripStatusLabel skyCatIndicator = new("● SkyCAT")
    {
        Name = "SkyCatReleaseIndicator", AutoSize = true, AccessibleName = "SkyCAT",
        Overflow = ToolStripItemOverflow.Never
    };

    private void ConfigureSkyCatIndicator()
    {
        StatusStrip.Items.Insert(StatusStrip.Items.IndexOf(RxCatLedLabel), skyCatIndicator);
        skyCatIndicator.Click += (_, _) => ReleaseSkyCatRadio();
        UpdateSkyCatIndicator();
    }

    private void ReleaseSkyCatRadio()
    {
        var cat = ctx.Settings.Cat;
        cat.RequestRadioRelease();
        // Dispose the CAT clients while their server can still acknowledge a
        // final release of application-owned PTT. Do not issue a new tune.
        try
        {
            // Do not leave a queued digital transmission waiting for the
            // next time the operator reconnects CAT.
            ctx.Ft4ConsolePanel?.HaltRadioTransmission();
            ctx.Q65ConsolePanel?.HaltRadioTransmission();
        }
        finally { ReleaseCatOwners(cat); }
    }

    private void ReleaseCatOwners(CatSettings cat)
    {
        try { ctx.CatControl.Shutdown(); }
        finally
        {
            try { ctx.IcomLanSpectrumPanel?.ReleaseSkyCatSession(); }
            finally
            {
                EmbeddedSkyCat.Apply(cat.Embedded);
                // A headless IC-705 CAT pipe can own the entire authenticated
                // LAN session even when the spectrum panel has never opened.
                if (ctx.DirectLanMediaOwner?.Capture?.ExternalCatPipeName != null)
                    ctx.DirectLanMediaOwner.Stop();
                ctx.Settings.SaveToFile();
                ShowCatStatus();
                UpdateSkyCatIndicator();
            }
        }
    }

    private void UpdateSkyCatIndicator()
    {
        var cat = ctx.Settings.Cat;
        bool zh = UiLocalizationService.Current == UiLanguage.SimplifiedChinese;
        (Color color, string state) = EmbeddedSkyCat.State switch
        {
            EmbeddedSkyCatHost.WorkerState.Ready => (Color.Green, zh ? "工作进程已就绪" : "Worker ready"),
            EmbeddedSkyCatHost.WorkerState.Starting => (Color.DarkOrange, zh ? "正在启动" : "Starting"),
            EmbeddedSkyCatHost.WorkerState.Stopping => (Color.DarkOrange, zh ? "正在释放电台" : "Releasing radio"),
            _ when cat.Embedded.Enabled => (Color.Red, zh ? "工作进程未运行" : "Worker not running"),
            _ => (SystemColors.GrayText, zh ? "已关闭" : "Off")
        };
        skyCatIndicator.ForeColor = color;
        skyCatIndicator.ToolTipText = zh
            ? $"SkyCAT：{state}。点击断开 RX CAT、TX CAT 与内置 SkyCAT；可在 CAT 设置中重新启用。"
            : $"SkyCAT: {state}. Click to disconnect RX CAT, TX CAT and embedded SkyCAT. Re-enable in CAT settings.";
    }
}
