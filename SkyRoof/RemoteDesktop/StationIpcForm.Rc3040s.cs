using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed partial class StationIpcForm
{
    private Task OpenRc3040sAsync()
    {
        using var dialog = new RemoteLocalizedForm { Text = "RC-3040S management / calibration", Width = 710, Height = 400,
            StartPosition = FormStartPosition.CenterParent };
        using var token = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        var speed = new NumericUpDown { Minimum = 15, Maximum = 10000, Value = 1000 };
        var measuredAz = new NumericUpDown { Maximum = 450, DecimalPlaces = 2 };
        var measuredEl = new NumericUpDown { Maximum = 180, DecimalPlaces = 2 };
        var result = new TextBox { Multiline = true, ReadOnly = true, Width = 650, Height = 170, ScrollBars = ScrollBars.Vertical };
        Rc3040sManagementReply? identity = null;
        Button Action(string text, string operation)
        {
            var button = new Button { Text = text, AutoSize = true };
            button.Click += async (_, _) =>
            {
                panel.Enabled = false;
                try
                {
                    var reply = await client.ManageRc3040sAsync(new() { Operation = operation, SpeedRaw = (int)speed.Value,
                        ExpectedFirmware = identity?.Firmware ?? "", ExpectedIdSuffix = identity?.IdSuffix ?? "",
                        MeasuredAzimuth = (double)measuredAz.Value, MeasuredElevation = (double)measuredEl.Value }, token.Token);
                    if (reply.Firmware.Length > 0) identity = reply;
                    if (operation == "restart") identity = null;
                    result.Text = reply.ToString();
                }
                catch (Exception error) { result.Text = error.Message; }
                finally { if (!dialog.IsDisposed) panel.Enabled = true; }
            };
            return button;
        }
        panel.Controls.Add(Row(Action("READ CONTROLLER (STOP)", "read")));
        panel.Controls.Add(Row("Raw speed", speed, Action("SET AZ", "speed-az"), Action("SET EL", "speed-el"),
            Action("RESTART", "restart")));
        panel.Controls.Add(Row("Measured AZ", measuredAz, "EL", measuredEl, Action("COMPARE C2", "calibration-sample")));
        panel.Controls.Add(result);
        panel.Controls.Add(new Label { AutoSize = true, Text = "Management stops pointing. Calibration compares independent shaft angles; no firmware zero write." });
        dialog.Controls.Add(panel);
        dialog.ShowDialog(this);
        token.Cancel();
        return Task.CompletedTask;
    }
}
