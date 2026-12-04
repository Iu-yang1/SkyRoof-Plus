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
  public partial class FrequencyWidget : UserControl
  {
    public Context ctx;
    public RadioLink RadioLink = new();
    private bool Changing;
    private readonly FrequencyEntryForm FrequencyDialog = new();
    private readonly Slicer.Mode[] LsbModes = [Slicer.Mode.LSB, Slicer.Mode.LSB_D];
    private readonly Slicer.Mode[] FmModes = [Slicer.Mode.FM, Slicer.Mode.FM_D];

    // Transverter band the SDR is currently centered on (null when transverter is disabled
    // or no SDR band matches the active RF). Owned by XverterSetSlicerFrequency, which uses it
    // to detect band changes and retune the SDR to the center of the new band.
    private TransverterBand? XverterBand;

    // cached so the Terrestrial/normal toggle does not allocate (and leak) a new font each update
    private readonly Font DownlinkRegularFont, DownlinkBoldFont;
    private readonly ContextMenuStrip PttMenu = new();
    private ToolStripItem? AfcContextMenuItem;
    private long SuppressCatTuneFeedbackUntil;
    public FrequencyWidget()
    {
      InitializeComponent();
      InitializeTxAfc();
      DownlinkRegularFont = DownlinkLabel.Font;
      DownlinkBoldFont = new Font(DownlinkLabel.Font, FontStyle.Bold);
      Changing = true;
      DownlinkModeCombobox.DataSource = Enum.GetValues(typeof(Slicer.Mode));
      UplinkModeCombobox.DataSource = Enum.GetValues(typeof(Slicer.Mode));
      DownlinkModeCombobox.SelectedIndex = 0;
      UplinkModeCombobox.SelectedIndex = 0;
      Changing = false;
      // The ruler is intentionally not constrained by the old ±25 kHz manual/RIT UI range.
      // Keep the numeric controls broad enough to display any practical tuning position.
      const decimal WideTuningLimitKhz = 2000000m;
      RitSpinner.Minimum = -WideTuningLimitKhz;
      RitSpinner.Maximum = WideTuningLimitKhz;
      DownlinkManualSpinner.Minimum = -WideTuningLimitKhz;
      DownlinkManualSpinner.Maximum = WideTuningLimitKhz;
      UplinkManualSpinner.Minimum = -WideTuningLimitKhz;
      UplinkManualSpinner.Maximum = WideTuningLimitKhz;

      BuildCtcssMenu();
      BuildPttMenu();
      // Preserve the existing nominal/corrected frequency popup shared by
      // both RX and TX labels, then append AFC as an additional command.
      contextMenuStrip1.Items.Add(new ToolStripSeparator());
      AfcContextMenuItem = contextMenuStrip1.Items.Add(
        UiLocalizationService.Get("FrequencyWidget.AfcMenu"), null,
        (_, _) => OpenAfcWindow());
      DownlinkLabel.ContextMenuStrip = contextMenuStrip1;
      DownlinkFrequencyLabel.DoubleClick += (_, _) => OpenAfcWindow();
      toolTip1.SetToolTip(RxAfcCheckbox,
        UiLocalizationService.Get("FrequencyWidget.AfcHint"));
    }

    internal void AttachTransmitButton(Control host)
    {
      if (TxBtn.Parent != host)
      {
        TxBtn.Parent?.Controls.Remove(TxBtn);
        host.Controls.Add(TxBtn);
      }

      TxBtn.Dock = DockStyle.Fill;
      TxBtn.Margin = Padding.Empty;

      // The old dedicated arrow button duplicated the CTCSS menu and consumed
      // scarce frequency-widget space. CTCSS is available again from the
      // transmit button's right-click menu.
      CtcssBtn.Visible = false;
    }

    internal string GetBandName(bool uplink)
    {
      var freq = uplink ? RadioLink.CorrectedUplinkFrequency : RadioLink.CorrectedDownlinkFrequency;
      if (SatnogsDbTransmitter.IsUhfFrequency(freq))
        return "70cm";
      else if (SatnogsDbTransmitter.IsVhfFrequency(freq))
        return "2m";
      else
        return string.Empty;
    }
    //                                 set from outside
  }
}
