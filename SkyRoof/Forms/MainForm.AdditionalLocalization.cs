namespace SkyRoof;

public partial class MainForm
{
    private readonly Dictionary<ToolStripItem, string> extraMenuCaptions = new();

    private void ApplyAdditionalMenuLocalization()
    {
        foreach (var item in EnumerateMenuItems(menuStrip1.Items))
        {
            if (MenuResources.ContainsKey(item.Name) || item is ToolStripSeparator) continue;
            if (!extraMenuCaptions.TryGetValue(item, out var source))
            {
                source = item.Text;
                if (string.IsNullOrWhiteSpace(source)) continue;
                extraMenuCaptions[item] = source;
            }
            item.Text = RemoteDesktop.RemoteUi.Text(source);
        }
        EnableRotatorMNU.Text = RemoteDesktop.RemoteUi.Text("Enable");
        TrackRotatorMNU.Text = RemoteDesktop.RemoteUi.Text("Track");
    }
}
