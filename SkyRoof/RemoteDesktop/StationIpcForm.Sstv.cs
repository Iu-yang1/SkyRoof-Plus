namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private Task OpenSstvAsync()
    {
        string call = QsoField("MY CALL");
        string grid = QsoField("MY GRID");
        using var panel = new SstvConsolePanel(client,
            call.Length > 0 ? call : autoCall.Text,
            grid.Length > 0 ? grid : autoGrid.Text, QsoField("SAT"));
        panel.ShowDialog(this);
        return Task.CompletedTask;
    }
}
