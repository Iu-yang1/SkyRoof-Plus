namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private async Task ShowDiagnosticsAsync()
    {
        var report = await client.DiagnoseAsync(lifetime.Token);
        using var dialog = new RemoteLocalizedForm { Text = "Station diagnostics · " + report.StationId, ClientSize = new Size(760, 440), StartPosition = FormStartPosition.CenterParent };
        var output = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false };
        output.Lines = new[] { "Supervisor: " + report.SupervisorState, "" }.Concat(report.Components.Select(row =>
            $"{row.Name} | {row.State} | PID {row.Pid} | Failures {row.FailureCount} | {row.Detail}" +
            (row.HasExitCode ? $" | Exit {row.ExitCode}" : ""))).ToArray();
        dialog.Controls.Add(output);
        dialog.ShowDialog(this);
    }
}
