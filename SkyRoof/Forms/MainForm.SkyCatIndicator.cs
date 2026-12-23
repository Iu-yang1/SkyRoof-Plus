namespace SkyRoof;

public partial class MainForm
{
    private ToolStripStatusLabel? skyCatLed, skyCatText;
    private bool restoreAfterSkyCatExit;

    private void ConfigureSkyCatIndicator()
    {
        (skyCatLed, skyCatText) = InsertSkyCatIndicator(StatusStrip, RxCatLedLabel, RxCatStatusLabel,
            (_, _) => ToggleSkyCatRadio(), StatusLabel_MouseEnter, StatusLabel_MouseLeave);
        UpdateSkyCatIndicator();
    }

    internal static (ToolStripStatusLabel Led, ToolStripStatusLabel Text) InsertSkyCatIndicator(
        StatusStrip bar, ToolStripStatusLabel rxLed, ToolStripStatusLabel rxText,
        EventHandler click, EventHandler enter, EventHandler leave)
    {
        ToolStripStatusLabel Peer(ToolStripStatusLabel sample, string name, string text)
        {
            var peer = new ToolStripStatusLabel { Name = name, Text = text, Font = sample.Font,
                AutoSize = sample.AutoSize, Size = sample.Size, Margin = sample.Margin,
                Padding = sample.Padding, Alignment = sample.Alignment, TextAlign = sample.TextAlign,
                Overflow = sample.Overflow, DisplayStyle = sample.DisplayStyle };
            peer.Click += click; peer.MouseEnter += enter; peer.MouseLeave += leave;
            return peer;
        }
        var led = Peer(rxLed, "SkyCatLedLabel", rxLed.Text);
        var text = Peer(rxText, "SkyCatStatusLabel", "SkyCAT");
        int i = bar.Items.IndexOf(rxLed);
        bar.Items.Insert(i, led);
        bar.Items.Insert(i + 1, text);
        return (led, text);
    }

    private void ToggleSkyCatRadio()
    {
        var cat = ctx.Settings.Cat;
        var state = EmbeddedSkyCat.State;
        if (state == EmbeddedSkyCatHost.WorkerState.Stopping && cat.CanRestoreRadioRoles)
        {
            bool queue = !restoreAfterSkyCatExit;
            restoreAfterSkyCatExit = queue;
            if (EmbeddedSkyCat.QueueReapplyWhileStopping(queue))
            {
                UpdateSkyCatIndicator();
                return;
            }
            // Child finished between the state read and the queue request.
            if (queue) CompleteQueuedSkyCatRestore();
            UpdateSkyCatIndicator();
            return;
        }
        if (cat.CanRestoreRadioRoles || cat.CanOfferLegacyWorkerRestore)
        {
            if (cat.CanRestoreRadioRoles)
            {
                if (!cat.TryRestoreRadioRoles()) return;
            }
            else
            {
                bool zh = UiLocalizationService.Current == UiLanguage.SimplifiedChinese;
                string prompt = zh ? "旧版本没有记录释放前的 RX/TX CAT 状态。仅用已保存的配置启动内置 SkyCAT，并让 RX CAT 与 TX CAT 保持关闭？"
                    : "The previous version did not save the RX/TX roles. Start only the embedded SkyCAT worker with your saved profile, leaving RX CAT and TX CAT off?";
                if (MessageBox.Show(this, prompt, "SkyCAT", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes ||
                    !cat.TryRestoreLegacyWorkerOnly()) return;
            }
            EmbeddedSkyCat.AllowOperatorRetry();
            ctx.CatControl.ApplySettings();
            ctx.Settings.SaveToFile();
        }
        else if (state == EmbeddedSkyCatHost.WorkerState.Off && cat.Embedded.Enabled &&
                 !ModifierKeys.HasFlag(Keys.Shift))
        {
            EmbeddedSkyCat.AllowOperatorRetry();
            ctx.CatControl.ApplySettings();
        }
        else if (cat.ActiveRoles != CatRadioRoles.None || state != EmbeddedSkyCatHost.WorkerState.Off)
        {
            ReleaseSkyCatRadio();
        }
        else
        {
            // A legacy release has no trustworthy previous RX/TX selections.
            // Open configuration rather than guessing a TX role or port.
            using var dialog = new SettingsDialog(ctx);
            dialog.ShowDialog(this);
        }
        UpdateSkyCatIndicator();
    }

    private void CompleteQueuedSkyCatRestore()
    {
        if (!restoreAfterSkyCatExit) return;
        restoreAfterSkyCatExit = false;
        var cat = ctx.Settings.Cat;
        // User settings may have changed while the old process exited.
        if (!cat.TryRestoreRadioRoles()) return;
        EmbeddedSkyCat.AllowOperatorRetry();
        ctx.CatControl.ApplySettings();
        ctx.Settings.SaveToFile();
    }

    private void ReleaseSkyCatRadio()
    {
        restoreAfterSkyCatExit = false;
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
        if (skyCatLed == null || skyCatText == null) return;
        var cat = ctx.Settings.Cat;
        bool zh = UiLocalizationService.Current == UiLanguage.SimplifiedChinese;
        (Color color, string state) = EmbeddedSkyCat.State switch
        {
            EmbeddedSkyCatHost.WorkerState.Ready => (Color.Lime, zh ? "工作进程已就绪" : "Worker ready"),
            EmbeddedSkyCatHost.WorkerState.Starting => (Color.DarkOrange, zh ? "正在启动" : "Starting"),
            EmbeddedSkyCatHost.WorkerState.Stopping => (Color.DarkOrange, zh ? "正在释放电台" : "Releasing radio"),
            _ when cat.Embedded.Enabled => (Color.Red, zh ? "工作进程未运行" : "Worker not running"),
            _ => (SystemColors.GrayText, zh ? "已关闭" : "Off")
        };
        string action = EmbeddedSkyCat.State switch
        {
            EmbeddedSkyCatHost.WorkerState.Stopping when restoreAfterSkyCatExit => zh ? "已排队重连；再次点击取消。" : "Reconnect queued. Click again to cancel.",
            EmbeddedSkyCatHost.WorkerState.Stopping when cat.CanRestoreRadioRoles => zh ? "点击在释放完成后重连。" : "Click to reconnect after release completes.",
            EmbeddedSkyCatHost.WorkerState.Stopping => zh ? "等待释放完成。" : "Waiting for release.",
            _ when cat.CanOfferLegacyWorkerRestore => zh ? "点击选择是否仅恢复内置 SkyCAT。" : "Click to choose whether to reconnect only the embedded SkyCAT worker.",
            _ when cat.CanRestoreRadioRoles => zh ? "点击恢复释放前的 CAT 连接。" : "Click to restore the previous CAT connections.",
            EmbeddedSkyCatHost.WorkerState.Off when cat.Embedded.Enabled => zh ? "确认电台 PTT 已关闭后点击重试；Shift+点击释放。" : "Verify PTT is off, then click to retry; Shift-click to release.",
            _ when cat.ActiveRoles != CatRadioRoles.None => zh ? "点击关闭 RX CAT、TX CAT 并释放电台。" : "Click to disconnect RX CAT, TX CAT and release the radio.",
            _ => zh ? "点击设置 CAT；不会自动启用收发。" : "Click to configure CAT; no RX/TX role will be enabled automatically."
        };
        skyCatLed.ForeColor = color;
        skyCatLed.ToolTipText = skyCatText.ToolTipText = $"SkyCAT: {state}. {action}";
    }
}
