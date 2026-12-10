using System.Windows.Forms;
using SkyRoof.RemoteDesktop;
using Xunit;

namespace VE3NEA.Dsp.Tests;

[Collection("BilingualUiAcceptance")]
public sealed class RemoteDesktopUiSmokeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WorkbenchHasNativeControlsAndNoAutomaticHardwareStartupOnConstruction(bool remote)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var previous = SkyRoof.UiLocalizationService.Current;
            SkyRoof.UiLocalizationService.Apply(SkyRoof.UiLanguage.English);
            try
            {
                using var form = remote
                    ? new StationIpcForm(StationIpcClient.ConnectRemote(new Uri("https://station.example"), "offline-test-token"),
                        "remote-ui", "https://station.example", false)
                    : new StationIpcForm("skyroof-offline-ui-" + Guid.NewGuid().ToString("N"));
                const string schema = """
                    {"id":"fixture","norad":[12345],"default":"data","dispatch":{"field":"type","cases":{"1":"data"}},
                     "layouts":{"_header":{"fields":[{"name":"type","bits":8}]},
                     "data":{"extends":"_header","fields":[{"name":"group","repeat":{"count":3},"fields":[
                     {"name":"Voltage","bits":12,"if":"type == 1","expr":"x * 0.1","enum":{"0":"off"},"hidden":false}]}]}},
                     "skyroofRoute":{"version":"2","innerTransport":false}}
                    """;
                using var editor = new ReplayDefinitionEditorForm(12345, schema);
                Assert.NotEmpty(Descendants<TreeView>(editor));
                Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(schema),
                    System.Text.Json.Nodes.JsonNode.Parse(editor.SnapshotDefinition())));
                var workspace = form.Controls.OfType<RemoteDockWorkspace>().Single();
                Assert.Equal(12, workspace.Panes.Count);
                var replay = Assert.Single(workspace.Panes, pane => pane.Text == "Offline Telemetry");
                Assert.Single(Descendants<OfflineTelemetryWorkspace>(replay));
                var replayButtons = Descendants<Button>(replay).Select(b => b.Text).ToArray();
                Assert.Contains("Import / inspect", replayButtons);
                Assert.Contains("Start decoding", replayButtons);
                var start = Assert.Single(Descendants<Button>(replay), b => b.Text == "Start decoding");
                Assert.False(start.Enabled);
                for (Control? parent = start.Parent; parent is not null && parent != replay; parent = parent.Parent)
                    Assert.IsNotType<TabPage>(parent);
                var replayTabs = Assert.Single(Descendants<TabControl>(replay), t => t.Name == "ReplayResultTabs");
                var inspector = Assert.Single(Descendants<SplitContainer>(replay), s => s.Name == "ReplayInspectorSplit");
                Assert.True(inspector.Panel2Collapsed);
                var signal = Assert.Single(Descendants<TableLayoutPanel>(replay), p => p.Name == "ReplaySignalMonitor");
                Assert.Single(Descendants<ReplayWaterfallView>(signal));
                var inspectorTabs = Assert.Single(Descendants<TabControl>(replay), t => t.Name == "ReplayInspectorTabs");
                Assert.Equal(new[] { "Parsed fields", "Raw frame", "Signal quality" }, inspectorTabs.TabPages.Cast<TabPage>().Select(t => t.Text));
                Assert.Single(Descendants<Control>(replay), c => c.Name == "ReplayEventTrack");
                Assert.Single(Descendants<ListView>(replayTabs.TabPages[5]), c => c.Columns.Count == 2);
                Assert.Equal(new[] { "Replay results", "Data trends", "Advanced settings", "Analysis tools", "Media products", "Telemetry overview" }, replayTabs.TabPages.Cast<TabPage>().Select(t => t.Text));
                Assert.Empty(Descendants<TextBox>(signal).Where(t => t.Multiline));
                Assert.Empty(Descendants<TextBox>(replayTabs.TabPages[2]).Where(t => t.Multiline));
                Assert.Empty(Descendants<TextBox>(replayTabs.TabPages[3]).Where(t => t.Multiline));
                Assert.Contains(Descendants<CheckBox>(signal), c => c.Text == "Automatic tuning" && c.Checked);
                Assert.Contains(Descendants<CheckedListBox>(replayTabs.TabPages[3]), c => c.CheckOnClick);
                Assert.Contains(Descendants<ListView>(replayTabs.TabPages[3]), c => c.CheckBoxes && c.Columns.Count == 4);
                var frameList = Assert.Single(Descendants<ListView>(replayTabs.TabPages[0]), list => list.Columns.Count == 6);
                Assert.True(frameList.VirtualMode);
                Assert.Contains(Descendants<CheckBox>(replay), c => c.Text == "Pin frame" && !c.Checked);
                Assert.Contains(Descendants<CheckBox>(replay), c => c.Text == "Show failed frames" && !c.Checked);
                Assert.Contains(Descendants<ComboBox>(replayTabs.TabPages[1]), c => c.Items.Contains("SNR / CFO"));
                using var trajectory = new ReplayTrajectoryEditor(Array.Empty<SkyRoof.Remote.Ipc.ReplayFrequencyKnot>(), 48000, 120);
                Assert.Single(Descendants<ReplayBufferedPlot>(trajectory));
                Assert.Single(Descendants<DataGridView>(trajectory));
                Assert.Contains("Scan selected range", replayButtons);
                Assert.Contains("Browse all telemetry", replayButtons);
                Assert.Contains("Reparse archived frames", replayButtons);
                Assert.Contains("Jump playback", replayButtons);
                Assert.Contains("Telemetry definition library", replayButtons);
                Assert.Contains("Open derived results", replayButtons);
                Assert.Contains("Save frame BIN", replayButtons);
                Assert.Contains("Copy HEX", replayButtons);
                Assert.Contains("Export raw frames", replayButtons);
                Assert.Contains(Descendants<CheckBox>(replayTabs.TabPages[2]), c => c.Text == "Follow playback" && c.Checked);
                Assert.Contains("Stop", replayButtons);
                Assert.DoesNotContain("HOLD PTT", replayButtons);
                Assert.DoesNotContain("STOP TX", replayButtons);
                var arica = Assert.Single(workspace.Panes, pane => pane.Text == "ARICA-2");
                Assert.Contains("Request group", Descendants<Button>(arica).Select(b => b.Text));
                Assert.Contains("STOP TX", Descendants<Button>(arica).Select(b => b.Text));
                Assert.False(Assert.Single(Descendants<Button>(arica), b => b.Text == "Request group").Enabled);
                Assert.Contains("AUTO QSO", workspace.Panes.Select(page => page.Text));
                Assert.All(workspace.Panes, pane => Assert.True(pane.HideOnClose));
                var buttons = workspace.Panes.SelectMany(Descendants<Button>).Select(button => button.Text).ToArray();
                Assert.Contains("START AUTO QSO", buttons);
                Assert.Contains("STOP AUTO QSO", buttons);
                Assert.Contains("USE MOON JOB", buttons);
                Assert.Contains("APPLY FIELDS", buttons);
                Assert.Contains("PREDICT", buttons);
                Assert.Contains("PARK", buttons);
                Assert.Contains("HOLD PTT", buttons);
                Assert.Contains("PLAY RX", buttons);
                Assert.Contains(workspace.Panes.SelectMany(Descendants<SkyRoof.IcomLanSpectrumView>), view => view is not null);
                Assert.Contains("STATION SDR", buttons);
                Assert.Contains("STATION CAMERA", buttons);
                Assert.Contains("START / APPLY CW", buttons);
                Assert.Contains("TELEMETRY MEDIA HISTORY", buttons);
                Assert.Contains("SSTV WORKSPACE", buttons);
                Assert.Contains("Raw JSON", workspace.Panes.SelectMany(Descendants<CheckBox>).Select(box => box.Text));
                Assert.Contains(workspace.Panes.SelectMany(Descendants<ComboBox>), box => box.Items.Contains("DeepCW") && box.Items.Contains("NewCW"));
                Assert.Contains("FIND PASSES", buttons);
                Assert.Contains("START SCHEDULE", buttons);
                Assert.Contains("QUEUE PASS", buttons);
                Assert.Contains("DRAFT TIMELINE", buttons);
                Assert.Contains("SATELLITE GROUPS / TIMELINE", buttons);
                Assert.Contains("SYNC QRZ", buttons);
                Assert.Contains("PREVIEW HISTORY PAGE", buttons);
                Assert.Contains("GROUND TRACK", buttons);
                Assert.Contains("RESET MAP", buttons);
                Assert.Contains("IMPORT ADIF", buttons);
                Assert.Contains("SYNC WAVELOG", buttons);
                Assert.Contains("IMPORT LEGACY SKYROOF LOGS", buttons);
                Assert.Equal(12, workspace.Panes.Select(pane => pane.LayoutKey).Distinct().Count());
                Assert.Contains("SAVE QSO", buttons);
                Assert.Contains("EDIT SELECTED QSO", buttons);
                Assert.Contains("DELETE SELECTED QSO", buttons);
                Assert.Contains("RECORD WAV", buttons);
                Assert.Contains("START AFC", buttons);
                Assert.Contains("APPLY TARGET", buttons);
                Assert.Contains("START STATION AFC", buttons);
                Assert.Contains("STOP STATION AFC", buttons);
                Assert.Contains("START STATION RECORD", buttons);
                Assert.Contains("STOP STATION RECORD", buttons);
                Assert.Contains("REFRESH STATION FILES", buttons);
                Assert.Contains("DOWNLOAD WAV", buttons);
                Assert.Contains("CANCEL DOWNLOAD", buttons);
                Assert.Contains("DELETE STATION FILE", buttons);
                Assert.Contains("Resume after service restart", workspace.Panes.SelectMany(Descendants<CheckBox>).Select(box => box.Text));
                Assert.Contains("GPU / online map", workspace.Panes.SelectMany(Descendants<CheckBox>).Select(box => box.Text));
                Assert.Single(workspace.Panes.SelectMany(Descendants<TextBox>), box => box.UseSystemPasswordChar);
                var keys = workspace.Panes.Select(pane => pane.LayoutKey).ToArray();
                SkyRoof.UiLocalizationService.Apply(SkyRoof.UiLanguage.SimplifiedChinese);
                Assert.Contains("自动通联", workspace.Panes.Select(pane => pane.Text));
                Assert.Contains("离线遥测解码", workspace.Panes.Select(pane => pane.Text));
                Assert.Contains("开始解码", Descendants<Button>(replay).Select(b => b.Text));
                Assert.Contains("启动自动通联", workspace.Panes.SelectMany(Descendants<Button>).Select(button => button.Text));
                Assert.Equal(keys, workspace.Panes.Select(pane => pane.LayoutKey).ToArray());
                SkyRoof.UiLocalizationService.Apply(SkyRoof.UiLanguage.English);
                Assert.Contains("AUTO QSO", workspace.Panes.Select(pane => pane.Text));
                Assert.Contains("START AUTO QSO", workspace.Panes.SelectMany(Descendants<Button>).Select(button => button.Text));
            }
            catch (Exception error) { failure = error; }
            finally { SkyRoof.UiLocalizationService.Apply(previous); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "Remote form construction timed out.");
        if (failure is not null) throw new InvalidOperationException("Remote desktop UI construction failed.", failure);
    }

    private static IEnumerable<T> Descendants<T>(Control root) where T : Control
    {
        foreach (Control control in root.Controls)
        {
            if (control is T typed) yield return typed;
            foreach (var child in Descendants<T>(control)) yield return child;
        }
    }
}
