namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private Task ShowCameraAsync()
    {
        if (autoConnection is null)
        {
            MessageBox.Show(this, "Connect the verified Web Host under AUTO QSO first.");
            return Task.CompletedTask;
        }
        using var dialog = new RemoteCameraDialog(autoConnection.Camera);
        dialog.ShowDialog(this);
        return Task.CompletedTask;
    }
}
