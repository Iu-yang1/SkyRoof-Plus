namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private Task ShowSdrAsync()
    {
        using var dialog = new RemoteSdrDialog(client);
        dialog.ShowDialog(this);
        return Task.CompletedTask;
    }
}
