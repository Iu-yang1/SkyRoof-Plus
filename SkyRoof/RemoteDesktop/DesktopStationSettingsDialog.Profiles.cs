namespace SkyRoof.RemoteDesktop;

internal sealed partial class DesktopStationSettingsDialog
{
    private readonly ComboBox profileName = new() { Width = 180, DropDownStyle = ComboBoxStyle.DropDown };

    private FlowLayoutPanel ProfileRow()
    {
        RefreshProfileNames();
        return Row("Station profile", profileName, Button("LOAD PROFILE", LoadProfileAsync), Button("SAVE PROFILE", SaveProfileAsync));
    }

    private void RefreshProfileNames()
    {
        var name = profileName.Text;
        profileName.Items.Clear();
        profileName.Items.AddRange(DesktopStationProfiles.List());
        profileName.Text = name;
    }

    private Task SaveProfileAsync()
    {
        DesktopStationProfiles.Save(profileName.Text.Trim(), ReadFields());
        RefreshProfileNames();
        status.Text = "Named profile saved. Active startup configuration is unchanged.";
        return Task.CompletedTask;
    }

    private Task LoadProfileAsync()
    {
        var value = DesktopStationProfiles.Load(profileName.Text.Trim());
        mode.SelectedIndex = (int)value.Mode;
        station.Text = value.StationId;
        pipe.Text = value.StationPipe;
        host.Text = value.HostOrigin;
        web.Text = value.WebOrigin;
        config.Text = value.ConfigurationFile;
        status.Text = "Profile loaded into the editor. SAVE applies it on next launch.";
        return Task.CompletedTask;
    }
}
