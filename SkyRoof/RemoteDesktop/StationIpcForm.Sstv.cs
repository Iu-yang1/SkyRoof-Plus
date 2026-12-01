namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private Task OpenSstvAsync()
    {
        using var dialog = new RemoteSstvDialog(client);
        dialog.ShowDialog(this);
        return Task.CompletedTask;
    }
}
