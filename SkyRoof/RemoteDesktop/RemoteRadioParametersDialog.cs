using SkyRoof.Remote.Ipc;

namespace SkyRoof.RemoteDesktop;

internal sealed class RemoteRadioParametersDialog : RemoteLocalizedForm
{
    private readonly IStationClient client;
    private bool singleReceiver;
    private readonly CancellationTokenSource stop = new();
    private readonly CheckBox sub = new() { Text = "SUB", AutoSize = true };
    private readonly ComboBox parameter = new() { Width = 130, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly ComboBox value = new() { Width = 190, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly NumericUpDown range = new() { Minimum = 1, Maximum = 3, Width = 50 };
    private readonly NumericUpDown edge = new() { Minimum = 1, Maximum = 4, Width = 50 };
    private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 55, AutoEllipsis = true };
    private readonly Button read = new() { Text = "READ", AutoSize = true };
    private readonly Button write = new() { Text = "APPLY", AutoSize = true };

    internal RemoteRadioParametersDialog(IStationClient client)
    {
        this.client = client;
        Text = "Station radio parameters · Icom / Hamlib";
        ClientSize = new Size(600, 250);
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), AutoScroll = true };
        parameter.Items.AddRange(["HAMLIB_LEVEL:READABLE", "HAMLIB_LEVEL:WRITABLE", "HAMLIB_FUNC:READABLE", "HAMLIB_FUNC:WRITABLE", "HAMLIB_PARM:READABLE", "HAMLIB_PARM:WRITABLE", "HAMLIB_LEVEL:RFPOWER", "HAMLIB_LEVEL:AGC", "HAMLIB_FUNC:NB", "RF_GAIN", "SELECT", "MODE", "SPAN", "EDGE", "REF", "SPEED", "TX", "CENTER", "VBW", "MARKER", "FIXED_EDGE"]);
        row.Controls.AddRange([sub, parameter, value, new Label { Text = "Range", AutoSize = true }, range,
            new Label { Text = "Edge", AutoSize = true }, edge, read, write,
            new Label { Text = "Hamlib: read capability list, then enter HAMLIB_LEVEL:token, HAMLIB_FUNC:token or HAMLIB_PARM:token. Icom RF_GAIN 0–255; SPAN Hz; REF dB.", AutoSize = true }]);
        Controls.Add(row);
        Controls.Add(status);
        parameter.SelectedIndexChanged += (_, _) => UpdateChoices();
        parameter.SelectedItem = "RF_GAIN";
        read.Click += async (_, _) => await AccessAsync(false);
        write.Click += async (_, _) => await AccessAsync(true);
        Shown += async (_, _) => await ReadModelAsync();
        FormClosing += (_, _) => stop.Cancel();
    }

    private async Task ReadModelAsync()
    {
        try
        {
            var snapshot = await client.ReadRadioAsync(stop.Token);
            if (IsDisposed || snapshot.RadioModel != "IC-705") return;
            singleReceiver = true;
            sub.Checked = false;
            sub.Visible = false;
            range.Maximum = 17;
            edge.Maximum = 3;
            parameter.Items.Remove("MARKER");
            parameter.Items.AddRange(["AF_GAIN", "WLAN_MOD_LEVEL", "DATA_OFF_MOD", "DATA_MOD"]);
            parameter.SelectedItem = "RF_GAIN";
            Text = "Station radio parameters · IC-705";
            UpdateChoices();
        }
        catch (Exception error) when (error is Grpc.Core.RpcException or OperationCanceledException or IOException)
        { if (!IsDisposed) status.Text = error.Message; }
    }

    private void UpdateChoices()
    {
        value.Items.Clear();
        value.Text = "";
        string[] choices = parameter.Text switch
        {
            "SELECT" when singleReceiver => ["MAIN"], "MODE" when singleReceiver => ["CENTER", "FIXED"],
            "SELECT" => ["MAIN", "SUB"], "MODE" => ["CENTER", "FIXED", "SCROLL-C", "SCROLL-F"],
            "SPAN" => ["2500", "5000", "10000", "25000", "50000", "100000", "250000", "500000"],
            "EDGE" when singleReceiver => ["1", "2", "3"], "EDGE" => ["1", "2", "3", "4"], "SPEED" => ["FAST", "MID", "SLOW"], "TX" => ["0", "1"],
            "CENTER" => ["FILTER", "CARRIER", "ABS"], "VBW" => ["NARROW", "WIDE"],
            "DATA_OFF_MOD" or "DATA_MOD" when singleReceiver => ["MIC", "USB", "MIC/USB", "WLAN"],
            "MARKER" => ["FILTER", "CARRIER"], _ => []
        };
        value.Items.AddRange(choices);
        range.Enabled = edge.Enabled = parameter.Text == "FIXED_EDGE";
    }

    private async Task AccessAsync(bool change)
    {
        read.Enabled = write.Enabled = parameter.Enabled = sub.Enabled = value.Enabled = range.Enabled = edge.Enabled = false;
        try
        {
            var request = new RadioParameterRequest { Parameter = parameter.Text, Sub = !singleReceiver && sub.Checked,
                Range = (int)range.Value, Edge = (int)edge.Value, Value = value.Text.Trim() };
            var result = change ? await client.WriteParameterAsync(request, stop.Token) :
                await client.ReadParameterAsync(request, stop.Token);
            if (!IsDisposed)
            {
                value.Text = result.Value;
                status.Text = "Radio readback: " + result.Parameter + " = " + result.Value;
            }
        }
        catch (Exception error) when (error is Grpc.Core.RpcException or OperationCanceledException or IOException)
        { if (!IsDisposed) status.Text = error.Message; }
        finally
        {
            if (!IsDisposed)
            {
                read.Enabled = write.Enabled = parameter.Enabled = sub.Enabled = value.Enabled = true;
                range.Enabled = edge.Enabled = parameter.Text == "FIXED_EDGE";
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { stop.Cancel(); stop.Dispose(); }
        base.Dispose(disposing);
    }
}
