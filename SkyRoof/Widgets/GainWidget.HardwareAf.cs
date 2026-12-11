using System.Globalization;
using System.Windows.Forms;

namespace SkyRoof
{
  public partial class GainWidget
  {
    private bool HardwareAfSelected;
    private CatControlEngine? HardwareAfBackend;
    private DateTime LastHardwareAfPollUtc;

    private void AddHardwareAfMenuItems()
    {
      var hardware = new ToolStripMenuItem(UiLocalizationService.Get("Gain.HardwareAf"))
      {
        Checked = HardwareAfSelected,
        Enabled = ctx.CatControl.GetIcomAfGainBackend() != null
      };
      hardware.Click += (_, _) => SelectHardwareAf(true);
      var software = new ToolStripMenuItem(UiLocalizationService.Get("Gain.SoftwareAf"))
      { Checked = !HardwareAfSelected };
      software.Click += (_, _) => SelectHardwareAf(false);
      AfSessionMenu.Items.Add(hardware);
      AfSessionMenu.Items.Add(software);
      AfSessionMenu.Items.Add(new ToolStripSeparator());
    }

    private void SelectHardwareAf(bool enabled)
    {
      HardwareAfSelected = enabled;
      HardwareAfBackend = null;
      LastHardwareAfPollUtc = DateTime.MinValue;
      LastRemoteAudioMode = !enabled && UseRsBa1Af;
      SetAfSliderRange(enabled);
      if (enabled)
      {
        ActiveAudioSession = null;
        AfGainSlider.Enabled = false;
        AfGainLabel.Text = "--";
        GainTips.SetToolTip(AfGainSlider, UiLocalizationService.Get("Gain.HardwareAf"));
      }
      ApplyAfGain();
    }

    private void SetAfSliderRange(bool hardware)
    {
      UpdatingSliders = true;
      try
      {
        AfGainSlider.Maximum = hardware ? 255 : 0;
        AfGainSlider.Minimum = hardware ? 0 : -50;
        AfGainSlider.TickFrequency = hardware ? 25 : 10;
      }
      finally { UpdatingSliders = false; }
    }

    private void RefreshHardwareAfBinding()
    {
      if (!HardwareAfSelected) return;
      var backend = ctx.CatControl.GetIcomAfGainBackend();
      if (!ReferenceEquals(backend, HardwareAfBackend))
      {
        HardwareAfBackend = backend;
        LastHardwareAfPollUtc = DateTime.MinValue;
        AfGainLabel.Text = "--";
        AfGainSlider.Enabled = false;
      }
      if (backend != null && DateTime.UtcNow - LastHardwareAfPollUtc > TimeSpan.FromSeconds(6)
        && backend.RequestIcomAfGainReadback())
        LastHardwareAfPollUtc = DateTime.UtcNow;
    }

    private void RequestHardwareAfGain()
    {
      AfGainLabel.Text = "--";
      if (ReferenceEquals(HardwareAfBackend, ctx.CatControl.GetIcomAfGainBackend()))
        HardwareAfBackend?.RequestIcomAfGainWrite(AfGainSlider.Value);
    }

    internal void ApplyRadioAfGainReadback(int? raw)
    {
      if (!HardwareAfSelected || HardwareAfBackend == null ||
        !ReferenceEquals(HardwareAfBackend, ctx.CatControl.GetIcomAfGainBackend())) return;
      AfGainSlider.Enabled = raw.HasValue;
      if (!raw.HasValue) { AfGainLabel.Text = "--"; return; }
      AfGainLabel.Text = raw.Value.ToString(CultureInfo.InvariantCulture);
      if (AfGainSlider.Capture) return;
      UpdatingSliders = true;
      try { AfGainSlider.Value = raw.Value; }
      finally { UpdatingSliders = false; }
    }
  }
}
