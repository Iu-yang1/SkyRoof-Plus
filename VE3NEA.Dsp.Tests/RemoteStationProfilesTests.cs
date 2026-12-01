using SkyRoof.RemoteDesktop;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class RemoteStationProfilesTests
{
    [Fact]
    public void NamedProfilesAreIndependentOfActiveStartup()
    {
        string root = Path.Combine(Path.GetTempPath(), "skyroof-profiles-" + Guid.NewGuid().ToString("N"));
        try
        {
            string active = Path.Combine(root, "startup.json");
            string profiles = Path.Combine(root, "profiles");
            new DesktopStationSettings().Save(active);
            DesktopStationProfiles.Save("Local", new DesktopStationSettings { Mode = DesktopStationMode.ServerWorkspace }, profiles);
            DesktopStationProfiles.Save("Remote", new DesktopStationSettings { Mode = DesktopStationMode.RemoteClient, StationId = "beta", HostOrigin = "https://beta.example" }, profiles);
            Assert.Equal(new[] { "Local", "Remote" }, DesktopStationProfiles.List(profiles));
            var remote = DesktopStationProfiles.Load("Remote", profiles);
            Assert.Equal("beta", remote.StationId);
            Assert.Equal("https://beta.example", remote.HostOrigin);
            Assert.Equal(DesktopStationMode.Standalone, DesktopStationSettings.Load(active).Mode);
            remote.Save(active);
            Assert.Equal(DesktopStationMode.RemoteClient, DesktopStationSettings.Load(active).Mode);
            Assert.Equal(DesktopStationMode.ServerWorkspace, DesktopStationProfiles.Load("Local", profiles).Mode);
            Assert.Throws<InvalidDataException>(() => DesktopStationProfiles.Load("../startup", profiles));
            Assert.Throws<FileNotFoundException>(() => DesktopStationProfiles.Load("Missing", profiles));
        }
        finally { Directory.Delete(root, true); }
    }
}
