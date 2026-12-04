using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.DirectoryServices;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using VE3NEA;
using SkyRoof.AFC;

namespace SkyRoof
{
  public partial class FrequencyWidget
  {
    private void TxBtn_Click(object sender, EventArgs e)
    {
      if (ctx.CatControl.Tx?.CanPtt() != true)
        return;

      var ptt = ctx.CatControl.Tx.Ptt == true;
      SetPtt(!ptt);
    }

    private void BuildPttMenu()
    {
      var bind = new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.BindPtt"));
      bind.Click += (_, _) => BindPhysicalPttKey();

      var clear = new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.ClearPtt"));
      clear.Click += (_, _) =>
      {
        ctx.PttHotkey?.UpdateSettings();
        ctx.Settings.Cat.PttHotkey = Keys.None;
        ctx.Settings.SaveToFile();
        ctx.PttHotkey?.UpdateSettings();
        UpdateTxButton();
      };

      var suppress = new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.SuppressPtt"))
      {
        CheckOnClick = true
      };
      suppress.Click += (_, _) =>
      {
        ctx.Settings.Cat.SuppressPttHotkey = suppress.Checked;
        ctx.Settings.SaveToFile();
      };

      // Restore the traditional right-click subtone controls on the PTT
      // button. The separate arrow menu remains internally for compatibility,
      // but the normal operator path is now one compact transmit control.
      var ctcssEnabled =
        new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.EnableCtcss"));
      ctcssEnabled.Click += CtcssEnabledMnu_Click;

      var ctcssTone =
        new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.CtcssTone"));
      foreach (double tone in CtcssTones.All)
        ctcssTone.DropDownItems.Add(
          MakeToneMenuItem(
            tone,
            CtcssToneMnu_Click));

      var armingTone =
        new ToolStripMenuItem(UiLocalizationService.Get("FrequencyWidget.ArmingTone"));
      foreach (double tone in CtcssTones.All)
      {
        var item =
          MakeToneMenuItem(
            tone,
            ArmingToneMnu_Click);
        if (tone == CtcssTones.ARMING_TONE)
          item.Font =
            new Font(
              item.Font,
              FontStyle.Bold);
        armingTone.DropDownItems.Add(item);
      }

      PttMenu.Opening += (_, _) => UpdatePttMenu(bind,clear,suppress,ctcssEnabled,ctcssTone,armingTone);
      PttMenu.Items.Add(bind);
      PttMenu.Items.Add(clear);
      PttMenu.Items.Add(suppress);
      PttMenu.Items.Add(new ToolStripSeparator());
      PttMenu.Items.Add(ctcssEnabled);
      PttMenu.Items.Add(ctcssTone);
      PttMenu.Items.Add(armingTone);
      TxBtn.ContextMenuStrip = PttMenu;
    }

    private void UpdatePttMenu(ToolStripMenuItem bind,ToolStripMenuItem clear,ToolStripMenuItem suppress,
      ToolStripMenuItem ctcssEnabled,ToolStripMenuItem ctcssTone,ToolStripMenuItem armingTone)
    {
        Keys key = ctx.Settings.Cat.PttHotkey;
        bind.Text = key == Keys.None
          ? UiLocalizationService.Get("FrequencyWidget.BindPtt")
          : UiLocalizationService.Format("FrequencyWidget.ChangePtt", key);
        clear.Text = UiLocalizationService.Get("FrequencyWidget.ClearPtt");
        suppress.Text = UiLocalizationService.Get("FrequencyWidget.SuppressPtt");
        ctcssEnabled.Text = UiLocalizationService.Get("FrequencyWidget.EnableCtcss");
        ctcssTone.Text = UiLocalizationService.Get("FrequencyWidget.CtcssTone");
        armingTone.Text = UiLocalizationService.Get("FrequencyWidget.ArmingTone");
        clear.Enabled = key != Keys.None;
        suppress.Checked = ctx.Settings.Cat.SuppressPttHotkey;

        var tx = ctx.CatControl.Tx;
        bool fmUplink =
          RadioLink.HasUplink &&
          RadioLink.TxCust != null &&
          FmModes.Contains(RadioLink.UplinkMode);

        bool canSetTone =
          fmUplink &&
          tx?.CanSetCtcssTone() == true;
        bool canEnable =
          fmUplink &&
          tx?.CanEnableCtcss() == true;

        ctcssEnabled.Enabled = canEnable;
        ctcssEnabled.Checked =
          fmUplink &&
          RadioLink.CtcssEnabled;

        ctcssTone.Enabled = fmUplink;
        foreach (ToolStripItem item in ctcssTone.DropDownItems)
        {
          if (item.Tag is not double tone)
            continue;

          item.Enabled = canSetTone;
          item.ToolTipText = canSetTone
            ? string.Empty
            : UiLocalizationService.Get("FrequencyWidget.NoCatToneCommand");
          ((ToolStripMenuItem)item).Checked =
            fmUplink &&
            tone == RadioLink.CtcssTone;
        }

        armingTone.Enabled =
          fmUplink &&
          tx?.CanSendArmingTone() == true;
    }

    private void BindPhysicalPttKey()
    {
      Keys? key = PttKeyCaptureForm.CaptureKey(
        this,
        ctx.Settings.Cat.PttHotkey);
      if (!key.HasValue)
        return;

      // Release only a PTT state actually initiated by the old physical key.
      ctx.PttHotkey?.UpdateSettings();

      ctx.Settings.Cat.PttHotkey = key.Value;
      ctx.Settings.SaveToFile();
      ctx.PttHotkey?.UpdateSettings();
      UpdateTxButton();
    }

    private void UpdateTxButton()
    {
      TxBtn.Visible = ctx.CatControl.Tx?.CanPtt() == true;
      var ptt = ctx.CatControl.Tx?.Ptt == true;
      Keys hotkey = ctx.Settings.Cat.PttHotkey;

      TxBtn.Text = UiLocalizationService.Get(
        ptt ? "FrequencyWidget.StopTx" : "FrequencyWidget.Transmit");
      toolTip1.SetToolTip(TxBtn, hotkey == Keys.None
        ? UiLocalizationService.Get("FrequencyWidget.TxHintNone")
        : UiLocalizationService.Format("FrequencyWidget.TxHintBound", hotkey));

      // CTCSS/subtone controls live in the transmit button's right-click menu.
      CtcssBtn.Visible = false;
    }
    //                                      ctcss menu
    // the tone entries of both commands are created here, the fixed items are in the designer.
    // the arming tone is a one-shot action and has no check mark, the default tone is shown in bold
    private void BuildCtcssMenu()
    {
      var boldFont = new Font(CtcssMenu.Font, FontStyle.Bold);

      foreach (double tone in CtcssTones.All)
      {
        SendToneMnu.DropDownItems.Add(MakeToneMenuItem(tone, CtcssToneMnu_Click));

        var armingItem = MakeToneMenuItem(tone, ArmingToneMnu_Click);
        if (tone == CtcssTones.ARMING_TONE) armingItem.Font = boldFont;
        SendArmingToneMnu.DropDownItems.Add(armingItem);
      }
    }

    private ToolStripMenuItem MakeToneMenuItem(double tone, EventHandler handler)
    {
      var item = new ToolStripMenuItem(CtcssTones.Format(tone)) { Tag = tone };
      item.Click += handler;
      return item;
    }

    private void CtcssBtn_MouseDown(object sender, MouseEventArgs e)
    {
      CtcssMenu.Show(CtcssBtn, new Point(CtcssBtn.Width, CtcssBtn.Height), ToolStripDropDownDirection.BelowLeft);
    }

    // reflect the state of the active transmitter, and what the connected radio can do.
    // unavailable commands are disabled with an explanation, never hidden
    private void CtcssMenu_Opening(object sender, CancelEventArgs e)
    {
      var tx = ctx.CatControl.Tx;
      bool canSetTone = tx?.CanSetCtcssTone() == true;
      bool hasTransmitter = RadioLink.TxCust != null;

      SendToneMnu.Enabled = hasTransmitter && tx?.CanEnableCtcss() == true;
      SendToneMnu.ToolTipText = tx?.CanEnableCtcss() == true ? string.Empty :
        "The radio does not support switching the CTCSS encoder over CAT";

      SendArmingToneMnu.Enabled = tx?.CanSendArmingTone() == true;
      SendArmingToneMnu.ToolTipText = SendArmingToneMnu.Enabled ? string.Empty :
        "The radio cannot select the tone or key the transmitter over CAT, send the arming tone from the front panel";

      CtcssEnabledMnu.Checked = hasTransmitter && RadioLink.CtcssEnabled;

      foreach (ToolStripItem item in SendToneMnu.DropDownItems)
      {
        if (item.Tag is not double tone) continue;
        item.Enabled = canSetTone;
        item.ToolTipText = canSetTone ? string.Empty :
          "The radio has no CAT command for the tone frequency, select the tone on the front panel";
        ((ToolStripMenuItem)item).Checked = hasTransmitter && tone == RadioLink.CtcssTone;
      }
    }

    // turns the encoder on and off without changing the tone selected for this transmitter
    private void CtcssEnabledMnu_Click(object sender, EventArgs e)
    {
      if (RadioLink.TxCust == null) return;

      RadioLink.CtcssEnabled = !RadioLink.CtcssEnabled;
      ctx.CatControl.Tx?.SetCtcssTone(RadioLink.CtcssTone, RadioLink.CtcssEnabled);
    }

    private void CtcssToneMnu_Click(object? sender, EventArgs e)
    {
      if (RadioLink.TxCust == null) return;

      if (sender is not ToolStripMenuItem { Tag: double tone }) return;
      RadioLink.CtcssTone = tone;
      ctx.CatControl.Tx?.SetCtcssTone(RadioLink.CtcssTone, RadioLink.CtcssEnabled);
    }

    private void ArmingToneMnu_Click(object? sender, EventArgs e)
    {
      ctx.CatControl.Tx?.SendArmingTone((double)((ToolStripMenuItem)sender).Tag ?? throw new InvalidOperationException("Missing arming tone"));
    }
  }
}
