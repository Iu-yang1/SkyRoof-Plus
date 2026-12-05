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
    internal void RefreshLocalizedUi()
    {
      // Display-only refresh: do not retune, reconnect, change PTT or reset
      // Doppler/manual-correction settings on a language change.
      DownlinkLabel.Text = UiLocalizationService.Get(
        RadioLink.IsTerrestrial ? "FrequencyWidget.Terrestrial"
        : !RadioLink.HasDownlink ? "FrequencyWidget.NoDownlink"
        : "FrequencyWidget.Downlink");
      UplinkLabel.Text = UiLocalizationService.Get(
        RadioLink.HasUplink ? "FrequencyWidget.Uplink" : "FrequencyWidget.NoUplink");
      if (AfcContextMenuItem != null)
        AfcContextMenuItem.Text = UiLocalizationService.Get("FrequencyWidget.AfcMenu");
      UiLocalizationService.ApplyToolStripItems(CtcssMenu.Items, nameof(FrequencyWidget));
      toolTip1.SetToolTip(RxAfcCheckbox,
        UiLocalizationService.Get("FrequencyWidget.AfcHint"));
      if (ctx == null) return;
      toolTip1.SetToolTip(DownlinkFrequencyLabel, MakeDownlinkTooltip());
      toolTip1.SetToolTip(UplinkFrequencyLabel, MakeUplinkTooltip());
      UpdateTxButton();
    }

    private void RadioLinkToUi()
    {
      Changing = true;

      DownlinkModeCombobox.SelectedItem = RadioLink.DownlinkMode;
      UplinkModeCombobox.SelectedItem = RadioLink.UplinkMode;

      RitCheckbox.Checked = RadioLink.RitEnabled;
      RitSpinner.Value = (decimal)(RadioLink.RitOffset / 1000d);

      RefreshDownlinkPresentation();
      RefreshUplinkPresentation();
      Changing = false;
      RxAfcCheckbox.Enabled = RadioLink.HasDownlink;
      SynchronizeTxAfc();
      FrequenciesToUi();
      ctx.WaterfallPanel?.ScaleControl.Refresh();
      ctx.WaterfallPanel?.WaterfallControl.OpenglControl.Refresh();
    }

    private void RefreshDownlinkPresentation()
    {
      if (RadioLink.IsTerrestrial)
      {
        DownlinkManualSpinner.Value = 0;

        DownlinkLabel.Text = UiLocalizationService.Get("FrequencyWidget.Terrestrial");
        DownlinkLabel.ForeColor = Color.Red;
        DownlinkLabel.Font = DownlinkBoldFont;

        DownlinkDopplerCheckbox.Visible = false;
        DownlinkDopplerLabel.BackColor = SystemColors.Control;

        DownlinkManualCheckbox.Visible = false;
        DownlinkManualSpinner.BackColor = SystemColors.Control;

        DownlinkManualSpinner.Enabled = false;
        DownlinkModeCombobox.Enabled = true;
        label3.Enabled = label4.Enabled = false;
      }
      else if (!RadioLink.HasDownlink)
      {
        DownlinkManualSpinner.Value = 0;

        DownlinkLabel.Text = UiLocalizationService.Get("FrequencyWidget.NoDownlink");
        DownlinkLabel.ForeColor = SystemColors.GrayText;
        DownlinkLabel.Font = DownlinkRegularFont;

        DownlinkDopplerCheckbox.Visible = false;
        DownlinkDopplerLabel.BackColor = SystemColors.Control;

        DownlinkManualCheckbox.Visible = false;
        DownlinkManualSpinner.BackColor = SystemColors.Control;

        DownlinkManualSpinner.Enabled = false;
        DownlinkModeCombobox.Enabled = false;
        label3.Enabled = label4.Enabled = false;
      }
      else
      {
        DownlinkDopplerCheckbox.Checked = RadioLink.DownlinkDopplerCorrectionEnabled;
        DownlinkManualCheckbox.Checked = RadioLink.DownlinkManualCorrectionEnabled;
        DownlinkManualSpinner.Value = (decimal)(RadioLink.DownlinkManualCorrection / 1000d);

        DownlinkLabel.Text = UiLocalizationService.Get("FrequencyWidget.Downlink");
        DownlinkModeCombobox.Enabled = true;
        DownlinkLabel.ForeColor = SystemColors.ControlText;
        DownlinkLabel.Font = DownlinkRegularFont;

        DownlinkDopplerCheckbox.Visible = true;
        DownlinkDopplerLabel.BackColor = SystemColors.Window;

        DownlinkManualCheckbox.Visible = true;
        DownlinkManualSpinner.BackColor = SystemColors.Window;


        DownlinkManualSpinner.Enabled = true;
        label3.Enabled = label4.Enabled = true;
      }

    }

    private void RefreshUplinkPresentation()
    {
      if (!RadioLink.HasUplink)
      {
        UplinkManualSpinner.Value = 0;

        UplinkLabel.Text = UiLocalizationService.Get("FrequencyWidget.NoUplink");

        UplinkDopplerCheckbox.Visible = false;
        UplinkDopplerLabel.BackColor = SystemColors.Control;

        UplinkManualCheckbox.Visible = false;
        UplinkManualSpinner.BackColor = SystemColors.Control;

        UplinkManualSpinner.Enabled = UplinkModeCombobox.Enabled = false;
        label5.Enabled = label6.Enabled = false;
      }
      else
      {
        UplinkDopplerCheckbox.Checked = RadioLink.UplinkDopplerCorrectionEnabled;
        UplinkManualCheckbox.Checked = RadioLink.UplinkManualCorrectionEnabled;
        UplinkManualSpinner.Value = (decimal)(RadioLink.UplinkManualCorrection / 1000d);

        UplinkLabel.Text = UiLocalizationService.Get("FrequencyWidget.Uplink");

        UplinkDopplerCheckbox.Visible = true;
        UplinkDopplerLabel.BackColor = SystemColors.Window;

        UplinkManualCheckbox.Visible = true;
        UplinkManualSpinner.BackColor = SystemColors.Window;

        UplinkManualSpinner.Enabled = UplinkModeCombobox.Enabled = true;
        label5.Enabled = label6.Enabled = true;
      }

    }

    private void FrequenciesToUi()
    {
      if (!RadioLink.HasDownlink)
        DownlinkFrequencyLabel.Text = "000,000,000";
      else if (ctx.Settings.Cat.RxCat.ShowCorrectedFrequency)
        DownlinkFrequencyLabel.Text = $"{RadioLink.CorrectedDownlinkFrequency:n0}*";
      else
        DownlinkFrequencyLabel.Text = $"{RadioLink.DownlinkFrequency:n0}";

      if (RadioLink.UplinkFrequency == 0)
        UplinkFrequencyLabel.Text = "000,000,000";
      else if (ctx.Settings.Cat.TxCat.ShowCorrectedFrequency)
        UplinkFrequencyLabel.Text = $"{RadioLink.CorrectedUplinkFrequency:n0}*";
      else
        UplinkFrequencyLabel.Text = $"{RadioLink.UplinkFrequency:n0}";

      string sign = RadioLink.DopplerFactor >= 0 ? "" : "+";
      double offset = -RadioLink.DownlinkFrequency * RadioLink.DopplerFactor;
      DownlinkDopplerLabel.Text = offset == 0 ? "0,000" : $"{sign}{offset:n0}";

      sign = RadioLink.DopplerFactor > 0 ? "+" : "";
      offset = RadioLink.UplinkFrequency * RadioLink.DopplerFactor;
      UplinkDopplerLabel.Text = offset == 0 ? "0,000" : $"{sign}{offset:n0}";

      // downlink
      bool bright = ctx.CatControl.Rx?.IsRunning ?? false;
      if (SatnogsDbTransmitter.IsUhfFrequency(RadioLink.DownlinkFrequency))
        DownlinkFrequencyLabel.ForeColor = bright ? Color.Cyan : Color.Teal;
      else if (SatnogsDbTransmitter.IsVhfFrequency(RadioLink.DownlinkFrequency))
        DownlinkFrequencyLabel.ForeColor = bright ? Color.Yellow : Color.Olive;
      else
        DownlinkFrequencyLabel.ForeColor = bright ? Color.White : Color.Gray;
      toolTip1.SetToolTip(DownlinkFrequencyLabel, MakeDownlinkTooltip());

      // uplink
      bright = ctx.CatControl.Tx?.IsRunning ?? false;
      if (!RadioLink.HasUplink)
        UplinkFrequencyLabel.ForeColor = Color.Gray;
      else if (RadioLink.Tx?.IsUhf((long)RadioLink.UplinkFrequency) == true)
        UplinkFrequencyLabel.ForeColor = bright ? Color.Cyan : Color.Teal;
      else if (RadioLink.Tx?.IsVhf((long)RadioLink.UplinkFrequency) == true)
        UplinkFrequencyLabel.ForeColor = bright ? Color.Yellow : Color.Olive;
      else
        UplinkFrequencyLabel.ForeColor = bright ? Color.White : Color.Gray;
      toolTip1.SetToolTip(UplinkFrequencyLabel, MakeUplinkTooltip());

      UpdateTxButton();
      ctx.FrequencyControlPanel?.RefreshFromRadioLink();    
    }

    private string MakeUplinkTooltip()
    {
      if (RadioLink.UplinkFrequency == 0)
        return UiLocalizationService.Get("FrequencyWidget.NoUplinkFrequency");

      string tooltip = UiLocalizationService.Format("FrequencyWidget.NominalFrequency", RadioLink.UplinkFrequency) + "\n";

      if (!RadioLink.IsTerrestrial)
        tooltip += UiLocalizationService.Format("FrequencyWidget.CorrectedFrequency", RadioLink.CorrectedUplinkFrequency) + "\n";

      if (RadioLink.IsTransponder)
        tooltip += UiLocalizationService.Format("FrequencyWidget.TransponderOffset", RadioLink.TransponderOffset) + "\n";

      var transverter = ctx.Settings.Transverter;
      if (transverter.TxCatOffsetEnabled)
      {
        var catBand = transverter.GetCatBand(RadioLink.CorrectedUplinkFrequency);
        if (catBand != null)
          tooltip += UiLocalizationService.Format("FrequencyWidget.CatTransverterIf", (RadioLink.CorrectedUplinkFrequency - catBand.LoOffset) / 1e6) + "\n";
      }

      return tooltip + "\n" + UiLocalizationService.Get("FrequencyWidget.RightClick");
    }

    private string MakeDownlinkTooltip()
    {
      if (!RadioLink.HasDownlink)
        return UiLocalizationService.Get("FrequencyWidget.NoDownlinkFrequency");

      string tooltip = UiLocalizationService.Format("FrequencyWidget.NominalFrequency", RadioLink.DownlinkFrequency) + "\n";

      if (!RadioLink.IsTerrestrial)
        tooltip += UiLocalizationService.Format("FrequencyWidget.CorrectedFrequency", RadioLink.CorrectedDownlinkFrequency) + "\n";

      if (RadioLink.IsTransponder)
        tooltip += UiLocalizationService.Format("FrequencyWidget.TransponderOffset", RadioLink.TransponderOffset) + "\n";

      if (RadioLink.XitOffset != 0)
        tooltip += UiLocalizationService.Format("FrequencyWidget.XitOffset", RadioLink.XitOffset) + "\n";

      var transverter = ctx.Settings.Transverter;
      if (transverter.SdrOffsetEnabled)
      {
        var sdrBand = transverter.GetSdrBand(RadioLink.CorrectedDownlinkFrequency);
        if (sdrBand != null)
          tooltip += UiLocalizationService.Format("FrequencyWidget.SdrTransverterIf", (RadioLink.CorrectedDownlinkFrequency - sdrBand.LoOffset) / 1e6) + "\n";
      }
      if (transverter.RxCatOffsetEnabled)
      {
        var catBand = transverter.GetCatBand(RadioLink.CorrectedDownlinkFrequency);
        if (catBand != null)
          tooltip += UiLocalizationService.Format("FrequencyWidget.CatTransverterIf", (RadioLink.CorrectedDownlinkFrequency - catBand.LoOffset) / 1e6) + "\n";
      }

      return tooltip + "\n" + UiLocalizationService.Get("FrequencyWidget.ClickForManualEntry")
        + "\n" + UiLocalizationService.Get("FrequencyWidget.RightClick");
    }

    public void UiToRadioLink()
    {
      if (DownlinkModeCombobox.SelectedItem is Slicer.Mode downlinkMode) RadioLink.DownlinkMode = downlinkMode;
      if (UplinkModeCombobox.SelectedItem is Slicer.Mode uplinkMode) RadioLink.UplinkMode = uplinkMode;

      RadioLink.RitEnabled = RitCheckbox.Checked;
      RadioLink.RitOffset = (double)RitSpinner.Value * 1000;

      RadioLink.DownlinkDopplerCorrectionEnabled = DownlinkDopplerCheckbox.Checked;
      RadioLink.DownlinkManualCorrectionEnabled = DownlinkManualCheckbox.Checked;
      RadioLink.DownlinkManualCorrection = (double)DownlinkManualSpinner.Value * 1000;

      RadioLink.UplinkDopplerCorrectionEnabled = UplinkDopplerCheckbox.Checked;
      RadioLink.UplinkManualCorrectionEnabled = UplinkManualCheckbox.Checked;
      RadioLink.UplinkManualCorrection = (double)UplinkManualSpinner.Value * 1000;

      RadioLink.ComputeFrequencies();
    }

    private void UiControl_Changed(object sender, EventArgs e)
    {
      if (Changing) return;
      UiToRadioLink();
      RadioLink.ComputeFrequencies();

      // Manual RX/TX corrections, modes and correction enable states are persistent
      // satellite/operator settings. Save them immediately instead of relying on the
      // application-close path, which may not run after an exception or forced exit.
      ctx.Settings.SaveToFile();

      RadioLinkToRadio();
      FrequenciesToUi();

      ctx.QsoEntryPanel?.SetMode();
    }
    //                                      menu
    private void contextMenuStrip1_Opening(object sender, CancelEventArgs e)
    {
      bool showCorrected = GetClickedControl(sender) == DownlinkFrequencyLabel ?
        ctx.Settings.Cat.RxCat.ShowCorrectedFrequency : ctx.Settings.Cat.TxCat.ShowCorrectedFrequency;

      ShowCorrectedFrequencyMNU.Checked = showCorrected;
      ShowNominalFrequencyMNU.Checked = !showCorrected;
    }

    private void ShowNominalFrequencyMNU_Click(object sender, EventArgs e)
    {
      if (GetClickedControl(sender) == DownlinkFrequencyLabel)
        ctx.Settings.Cat.RxCat.ShowCorrectedFrequency = false;
      else
        ctx.Settings.Cat.TxCat.ShowCorrectedFrequency = false;

      FrequenciesToUi();
    }

    private void ShowCorrectedFrequencyMNU_Click(object sender, EventArgs e)
    {
      if (GetClickedControl(sender) == DownlinkFrequencyLabel)
        ctx.Settings.Cat.RxCat.ShowCorrectedFrequency = true;
      else
        ctx.Settings.Cat.TxCat.ShowCorrectedFrequency = true;
      FrequenciesToUi();
    }

    private Label GetClickedControl(object sender)
    {
      if (sender is ToolStripDropDownItem menuItem && menuItem.Owner is { } menu) sender = menu;
      return (sender as ContextMenuStrip)?.SourceControl as Label ??
        throw new InvalidOperationException("Frequency menu has no source label.");
    }

    private void DownlinkFrequencyLabel_Click(object sender, EventArgs e)
    {
      FrequencyDialog.Location = Cursor.Position;
      FrequencyDialog.SetInitialFrequency(RadioLink.DownlinkFrequency, "Tune to Frequency");
      FrequencyDialog.ShowDialog();
      if (FrequencyDialog.EnteredFrequency > 0)
        SetTerrestrialFrequency(FrequencyDialog.EnteredFrequency);
    }

    internal void ResetDownlinkBaseFrequency()
    {
      if (RadioLink.IsTerrestrial ||
          !RadioLink.HasDownlink ||
          RadioLink.TxCust == null)
        return;
      RadioLink.ResetDownlinkBaseFrequency();
      ctx.Settings.SaveToFile();
      ctx.WaterfallPanel?.RefreshFrequencyLabels();
      RadioLinkToRadio();
      RadioLinkToUi();
    }

    internal void ResetUplinkBaseFrequency()
    {
      if (!RadioLink.HasUplink || RadioLink.TxCust == null) return;
      ResetEchoReferences();
      RadioLink.ResetUplinkBaseFrequency();
      if (RadioLink.TxCust is { } target)
        ctx.Settings.Satellites.SaveEchoCalibration(target, 0, DateTime.UtcNow);
      ctx.Settings.SaveToFile();
      RadioLinkToRadio();
      RadioLinkToUi();
    }

  }
}
