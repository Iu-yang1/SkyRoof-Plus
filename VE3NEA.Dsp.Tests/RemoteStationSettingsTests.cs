using System.Text.Json.Nodes;
using SkyRoof.RemoteDesktop;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class RemoteStationSettingsTests
{
    [Fact]
    public void StartupProfilePersistsAndDefaultsToLocalMode()
    {
        string root = Path.Combine(Path.GetTempPath(), "skyroof-profile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "profile.json");
            Assert.Equal(DesktopStationMode.Standalone, DesktopStationSettings.Load(path).Mode);
            var profile = new DesktopStationSettings { Mode = DesktopStationMode.ServerWorkspace,
                StationId = "beta", StationPipe = "skyroof-beta-station", HostOrigin = "https://station.example" };
            profile.Save(path);
            var restored = DesktopStationSettings.Load(path);
            Assert.Equal(profile.Mode, restored.Mode);
            Assert.Equal(profile.StationPipe, restored.StationPipe);
            Assert.Equal(profile.HostOrigin, restored.HostOrigin);
            Assert.Equal("SkyRoofRemote-beta", restored.ServiceName);
            profile.Mode = DesktopStationMode.Standalone;
            profile.Save(path);
            Assert.Equal(DesktopStationMode.Standalone, DesktopStationSettings.Load(path).Mode);
            Assert.Single(Directory.GetFiles(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("Standalone")]
    [InlineData("ServerWorkspace")]
    [InlineData("RemoteClient")]
    [InlineData("StandaloneIpc")]
    public void UnifiedStartupPreservesPersistedModeAndLegacyOverrideIsTransient(string modeName)
    {
        var mode = Enum.Parse<DesktopStationMode>(modeName);
        string root = Path.Combine(Path.GetTempPath(), "skyroof-startup-" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(root, "profile.json");
            Assert.Equal(DesktopStationMode.Standalone, DesktopStationSettings.ResolveStartup([], path).Mode);
            new DesktopStationSettings { Mode = mode }.Save(path);
            Assert.Equal(mode, DesktopStationSettings.ResolveStartup([], path).Mode);
            var legacy = DesktopStationSettings.ResolveStartup(["--remote-station", "skyroof-beta-station"], path);
            Assert.Equal(DesktopStationMode.ServerWorkspace, legacy.Mode);
            Assert.Equal("skyroof-beta-station", legacy.StationPipe);
            Assert.Throws<InvalidDataException>(() => DesktopStationSettings.ResolveStartup(["--remote-station", "invalid/pipe"], path));
            Assert.Equal(mode, DesktopStationSettings.ResolveStartup([], path).Mode);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("http://station.example")]
    [InlineData("https://user:pass@station.example")]
    [InlineData("https://station.example/foo")]
    public void HostOriginRejectsInsecureOrAmbiguousAddress(string address)
    {
        var profile = new DesktopStationSettings { HostOrigin = address };
        Assert.Throws<InvalidDataException>(profile.Validate);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8077", "", "http://127.0.0.1:8076")]
    [InlineData("https://station.example", "", "https://station.example")]
    [InlineData("http://127.0.0.1:9080", "http://127.0.0.1:9081", "http://127.0.0.1:9081")]
    public void NativeAndWebOriginsRemainIndependent(string native, string web, string expected)
    {
        var profile = new DesktopStationSettings { Mode = DesktopStationMode.RemoteClient,
            HostOrigin = native, WebOrigin = web };
        profile.Validate();
        Assert.Equal(native, profile.HostOrigin);
        Assert.Equal(expected, profile.EffectiveWebOrigin);
        profile.WebOrigin = "http://station.example";
        Assert.Throws<InvalidDataException>(profile.Validate);
    }

    [Fact]
    public void PersistentConfigurationRejectsStaleDesktopOrWebEdits()
    {
        string root = Path.Combine(Path.GetTempPath(), "skyroof-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "supervisor.json");
            const string original = """{"Processes":[{"Name":"Device","Executable":"dotnet","Environment":{"SKYROOF_CAT_PORT":"4532"}}]}""";
            File.WriteAllText(path, original);
            string revision = StationConfigurationFile.Revision(original);
            var document = StationConfigurationFile.Parse(original);
            StationConfigurationFields.SetEnvironment(document, "Device", "SKYROOF_CAT_PORT", "4533");
            StationConfigurationFile.Save(path, revision, document);
            var saved = StationConfigurationFile.Parse(File.ReadAllText(path));
            Assert.Equal("4533", StationConfigurationFields.ReadEnvironment(saved, "Device")["SKYROOF_CAT_PORT"]?.GetValue<string>());
            Assert.Equal("dotnet", saved["Processes"]?[0]?["Executable"]?.GetValue<string>());
            Assert.Throws<StationConfigurationConflictException>(() => StationConfigurationFile.Save(path, revision, document));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void HostKestrelSettingsCanBeEdited()
    {
        Assert.True(StationConfigurationFields.IsEditableKey("Host", "Kestrel__Endpoints__Native__Url"));
        Assert.False(StationConfigurationFields.IsEditableKey("Device", "Kestrel__Endpoints__Native__Url"));
        Assert.True(StationConfigurationFields.IsEditableKey("Device", "SKYROOF_CAT_HOST"));
        Assert.False(StationConfigurationFields.IsEditableKey("Host", "Kestrel__Endpoints__Native__Url;"));
    }

    [Fact]
    public void SharedRxChannelCountIsWrittenToAllFiveProcesses()
    {
        var document = new JsonObject { ["Processes"] = new JsonArray(new[] { "Device", "Station", "Media", "Dsp", "Host" }
            .Select(name => (JsonNode)new JsonObject { ["Name"] = name, ["Environment"] = new JsonObject() }).ToArray()) };
        StationConfigurationFields.SetEnvironment(document, "Media", "SKYROOF_RX_AUDIO_CHANNELS", "2");
        foreach (var name in new[] { "Device", "Station", "Media", "Dsp", "Host" })
            Assert.Equal("2", StationConfigurationFields.ReadEnvironment(document, name)["SKYROOF_RX_AUDIO_CHANNELS"]?.GetValue<string>());
        Assert.Throws<InvalidDataException>(() => StationConfigurationFields.SetEnvironment(document, "Media", "SKYROOF_RX_AUDIO_CHANNELS", "3"));
    }

    [Fact]
    public void AuthorizeDesktopPreservesOtherProcessConfigurationAndExistingSid()
    {
        var document = JsonNode.Parse("""
            {"Processes":[{"Name":"Station","Executable":"dotnet","Environment":{"SKYROOF_STATION_PIPE_CLIENT_SIDS":"S-1-5-21-1"}},
            {"Name":"Device","Environment":{"SKYROOF_ICOM_LAN_HOST":"192.0.2.10"}}]}
            """)?.AsObject() ?? throw new InvalidDataException();
        StationConfigurationFields.AddDesktopSid(document, "S-1-5-21-2");
        StationConfigurationFields.AddDesktopSid(document, "S-1-5-21-2");
        Assert.Equal("S-1-5-21-1;S-1-5-21-2", StationConfigurationFields.ReadEnvironment(document, "Station")["SKYROOF_STATION_PIPE_CLIENT_SIDS"]?.GetValue<string>());
        Assert.Equal("192.0.2.10", StationConfigurationFields.ReadEnvironment(document, "Device")["SKYROOF_ICOM_LAN_HOST"]?.GetValue<string>());
        Assert.Contains("SKYROOF_SDR_DEVICE_ARGS", StationConfigurationFields.ForProcess("Station"));
        Assert.Contains("SKYROOF_BOOTSTRAP_ADMIN_PASSWORD", StationConfigurationFields.ForProcess("Host"));
    }
}
