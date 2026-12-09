using SkyRoof.RemoteDesktop;
using WeifenLuo.WinFormsUI.Docking;

namespace SkyRoof;

internal sealed class OfflineTelemetryPanel : DockContent
{
    internal OfflineTelemetryPanel(LocalOfflineReplayClient client)
    {
        Text = RemoteUi.Text("Offline Telemetry");
        TabText = Text;
        Controls.Add(new OfflineTelemetryWorkspace(client, localFiles: true));
    }
}
