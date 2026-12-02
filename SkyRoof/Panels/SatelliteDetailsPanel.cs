using System.Data;
using System.Diagnostics;
using Serilog;
using WeifenLuo.WinFormsUI.Docking;

using VE3NEA;

namespace SkyRoof
{
  public partial class SatelliteDetailsPanel : DockContent
  {
    private readonly Context ctx;
    private SatnogsDbSatellite? Satellite;
    private Size DesignedSize;

    public SatelliteDetailsPanel()
    {
      InitializeComponent();
      SetLinkColors();
    }
    public SatelliteDetailsPanel(Context ctx)
    {
      Log.Information("Creating SatelliteDetailsPanel");
      this.ctx = ctx;

      InitializeComponent();
      SetLinkColors();
      DesignedSize = Size;

      ctx.SatelliteDetailsPanel = this;
      ctx.Presentation.SetPanelOpen(DesktopPanel.SatelliteDetails, true);

      SetSatellite();
    }

    // the default link color is blue, which is barely readable on the dark surface
    private void SetLinkColors()
    {
      ImageLabel.LinkColor = WebsiteLabel.LinkColor = SatnogsLabel.LinkColor = Theme.Link;
    }

    private long orbitDetailVersion;

    internal void RefreshLocalizedUi()
    {
      // Existing satellite object and asynchronous orbit-details task are
      // untouched; only its static labels and aliases need translation.
      if (Satellite == null) return;
      SatAkaLabel.Text = UiLocalizationService.Format("SatelliteDetails.Aka",
        string.Join(", ", Satellite.AllNames.Where(n => n != Satellite.name)));
      toolTip1.SetToolTip(SatAkaLabel, SatAkaLabel.Text);
    }

    public void SetSatellite(SatnogsDbSatellite? sat = null)
    {
      sat ??= ctx.SatelliteSelector.SelectedSatellite;
      Satellite = sat;
      RefreshOrbitDetailsAsync(sat, ++orbitDetailVersion).DoNotAwait();
      SatNameLabel.Text = sat.name;

      SatAkaLabel.Visible = sat.AllNames.Count > 1;
      SatAkaLabel.Text = UiLocalizationService.Format("SatelliteDetails.Aka",
        string.Join(", ", sat.AllNames.Where(s => s != sat.name)));
      toolTip1.SetToolTip(SatAkaLabel, SatAkaLabel.Text);

      ImageLabel.Visible = !string.IsNullOrEmpty(sat.image);
      WebsiteLabel.Visible = !string.IsNullOrEmpty(sat.website);
      SatnogsLabel.Visible = !sat.IsEphemerisTarget;

      SatellitePropertyGrid.SelectedObject = sat;
    }

    private async Task RefreshOrbitDetailsAsync(SatnogsDbSatellite sat, long request)
    {
      // Metadata is cheap, but PredictGeodetic may have to initialize
      // Orekit/IKVM frames. Do it outside the UI thread.
      await Task.Run(sat.ComputeOrbitDetails);
      if (!IsDisposed && !Disposing && request == orbitDetailVersion &&
          ReferenceEquals(Satellite, sat))
        SatellitePropertyGrid.Refresh();
    }

    private void SatelliteDetailsPanel_Shown(object? sender, EventArgs e)
    {
      ctx.Settings.Ui.RestorePropertyGridLabelWidth("SatelliteDetailsPanel", SatellitePropertyGrid);
    }

    private void SatelliteDetailsPanel_FormClosing(object sender, FormClosingEventArgs e)
    {
      Log.Information("Closing SatelliteDetailsPanel");
      ctx.SatelliteDetailsPanel = null;
      ctx.Presentation.SetPanelOpen(DesktopPanel.SatelliteDetails, false);
      ctx.Settings.Ui.SavePropertyGridLabelWidth("SatelliteDetailsPanel", SatellitePropertyGrid);
    }

    private void ImageLabel_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
    {
      ImageLabel.LinkVisited = true;
      Process.Start(new ProcessStartInfo($"https://db-satnogs.freetls.fastly.net/media/{Satellite.image}") { UseShellExecute = true });
    }

    private void WebsiteLabel_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
    {
      WebsiteLabel.LinkVisited = true;
      Process.Start(new ProcessStartInfo(Satellite.website) { UseShellExecute = true });
    }

    private void SatnogsLabel_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
    {
      SatnogsLabel.LinkVisited = true;
      Process.Start(new ProcessStartInfo($"https://db.satnogs.org/satellite/{Satellite.sat_id}") { UseShellExecute = true });
    }
  }
}
